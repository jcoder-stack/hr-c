using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using Shouldly;
using Shouldly.ShouldlyExtensionMethods;
using Volo.Abp.SettingManagement;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Calculation;

public class AttendanceDayManager_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly AttendanceDayManager _manager;
    private readonly ScheduleManager _schedules;
    private readonly IShiftRepository _shifts;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IPunchRecordRepository _punches;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IMakeupRequestRepository _makeups;
    private readonly IAttendanceDayRepository _days;
    private readonly ISettingManager _settingManager;
    private static readonly Guid Emp = AttendanceTestData.EmployeeAId;
    private static readonly DateOnly From = new(2026, 1, 5), To = new(2026, 1, 9);

    public AttendanceDayManager_Tests()
    {
        _manager = GetRequiredService<AttendanceDayManager>(); _schedules = GetRequiredService<ScheduleManager>();
        _shifts = GetRequiredService<IShiftRepository>(); _groups = GetRequiredService<IAttendanceGroupRepository>(); _assignments = GetRequiredService<IEmployeeAssignmentRepository>();
        _punches = GetRequiredService<IPunchRecordRepository>(); _leaves = GetRequiredService<ILeaveRequestRepository>(); _makeups = GetRequiredService<IMakeupRequestRepository>();
        _days = GetRequiredService<IAttendanceDayRepository>(); _settingManager = GetRequiredService<ISettingManager>();
    }

    private static DateTime L(int day, string hhmm) => new DateOnly(2026, 1, day).ToDateTime(TimeOnly.Parse(hhmm), DateTimeKind.Utc).AddHours(-8);

    // 本地(UTC+8)时刻转 UTC，用于跨月构造补卡审批完成时刻
    private static DateTime LocalUtc(DateOnly date, string hhmm) => date.ToDateTime(TimeOnly.Parse(hhmm), DateTimeKind.Utc).AddHours(-8);

    protected async Task<Guid> SeedFx4WeekAsync(int makeupDeadlineHours = 72)
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "FX4-" + Guid.NewGuid().ToString("N")[..6], "FX4", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(11, 50, 0)), new CheckInSegment(1, new TimeSpan(13, 20, 0), new TimeSpan(17, 30, 0)) }, 0, 0);
        Guid? s = shift.Id;
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G-" + Guid.NewGuid().ToString("N")[..6], "G", WorkPattern.Weekly(s!.Value, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) },
            makeupDeadlineHours);
        await WithUnitOfWorkAsync(async () =>
        {
            await _shifts.InsertAsync(shift); await _groups.InsertAsync(group);
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null));
        });
        await WithUnitOfWorkAsync(() => _schedules.GenerateAsync(new[] { Emp }, From, To.AddDays(7)));
        return group.Id;
    }

    private Task PunchAsync(int day, params string[] times) => WithUnitOfWorkAsync(async () =>
    {
        foreach (var t in times) await _punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, Emp, L(day, t), PunchSource.WeCom, PunchKind.Normal, $"zhangsan|2026-01-{day:00} {t}", null, null));
    });

    [Fact]
    public async Task Overtime_Minutes_Round_Trip()
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "FX2-" + Guid.NewGuid().ToString("N")[..6], "FX2", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(17, 30, 0)) }, 0, 0,
            new TimeSpan(11, 50, 0), new TimeSpan(13, 20, 0));
        shift.SetOvertimeStartTime(new TimeSpan(18, 15, 0));
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G-" + Guid.NewGuid().ToString("N")[..6], "G", WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) });
        group.SetOvertimeEnabled(true);
        await WithUnitOfWorkAsync(async () =>
        {
            await _shifts.InsertAsync(shift); await _groups.InsertAsync(group);
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null));
        });
        await WithUnitOfWorkAsync(() => _schedules.GenerateAsync(new[] { Emp }, From, To.AddDays(7)));
        await PunchAsync(5, "08:00", "20:40");
        await PunchAsync(10, "08:00", "17:30");

        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, new DateOnly(2026, 1, 10), null));

        var days = await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, From, new DateOnly(2026, 1, 10)));
        days.Single(d => d.Date == new DateOnly(2026, 1, 5)).Figures.OvertimeMinutes.ShouldBe(120);
        days.Single(d => d.Date == new DateOnly(2026, 1, 10)).Figures.OvertimeMinutes.ShouldBe(480);
    }

    [Fact]
    public async Task Manual_Settlement_Group_Writes_No_Day_Rows_And_Clears_Stale_Ones()
    {
        var groupId = await SeedFx4WeekAsync();
        await PunchAsync(5, "07:58", "11:51", "13:19", "17:31");
        var first = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        first.Succeeded.ShouldBe(5);

        // 组改成人工核算：这周五天全部跳过，之前算出来的五行要清掉，否则异常侧与月报还看得见
        await WithUnitOfWorkAsync(async () => { var g = await _groups.GetAsync(groupId); g.SetSettlementMode(SettlementMode.Manual); await _groups.UpdateAsync(g); });
        var manual = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        manual.Succeeded.ShouldBe(0); manual.Failed.ShouldBe(0); manual.Skipped.ShouldBe(5);
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, From, To))).ShouldBeEmpty();

        // 改回系统核算：五行重新出现
        await WithUnitOfWorkAsync(async () => { var g = await _groups.GetAsync(groupId); g.SetSettlementMode(SettlementMode.System); await _groups.UpdateAsync(g); });
        var back = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        back.Succeeded.ShouldBe(5);
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, From, To))).Count.ShouldBe(5);
    }

    [Fact]
    public async Task Presumed_Present_Group_Writes_Full_Attendance_Days_And_Switching_Back_Restores_Issues()
    {
        var groupId = await SeedFx4WeekAsync();
        await PunchAsync(6, "08:20", "11:50", "13:20", "17:30");   // 系统口径下迟到 20
        await WithUnitOfWorkAsync(() => _leaves.InsertAsync(new LeaveRequest(Guid.NewGuid(), null, Emp, "LV-0107", null)
            .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, new DateOnly(2026, 1, 7), new DateOnly(2026, 1, 7), DayPart.Morning, DayPart.Morning, null, null, "0.5天", 0.5m, DurationUnit.Days)));
        await WithUnitOfWorkAsync(async () => { var g = await _groups.GetAsync(groupId); g.SetSettlementMode(SettlementMode.PresumedPresent); await _groups.UpdateAsync(g); });

        (await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null))).Succeeded.ShouldBe(5);
        var days = await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, From, To));
        days.ShouldAllBe(d => d.SettlementMode == SettlementMode.PresumedPresent && d.Figures.IssueFlags == AttendanceIssueFlags.None && d.Figures.TotalWorkMinutes == 480);
        days.Single(d => d.Date == new DateOnly(2026, 1, 7)).Figures.LeaveMinutes.ShouldBe(230);

        await WithUnitOfWorkAsync(async () => { var g = await _groups.GetAsync(groupId); g.SetSettlementMode(SettlementMode.System); await _groups.UpdateAsync(g); });
        (await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null))).Changed.ShouldBe(5);
        days = await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, From, To));
        days.ShouldAllBe(d => d.SettlementMode == SettlementMode.System);
        days.Single(d => d.Date == new DateOnly(2026, 1, 6)).Figures.LateMinutes.ShouldBe(20);
    }

    [Fact]
    public async Task Days_After_The_Latest_Punch_Import_Are_Not_Calculated_And_Stale_Rows_Are_Cleared()
    {
        await SeedFx4WeekAsync();
        (await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null))).Succeeded.ShouldBe(5);

        // 打卡导出只到 1/7：之后的日子没有打卡数据，判出来就是整天旷工，不能当结果
        var batches = GetRequiredService<IImportBatchRepository>();
        await WithUnitOfWorkAsync(() => batches.InsertAsync(new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "punch.xlsx", dryRun: false)
            .Complete(1, 1, 0, 0, 0, 0, From, From.AddDays(2)), autoSave: true));
        // 试运行与回滚的批次不算数据
        await WithUnitOfWorkAsync(() => batches.InsertAsync(new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "dry.xlsx", dryRun: true)
            .Complete(1, 1, 0, 0, 0, 0, From, To), autoSave: true));
        await WithUnitOfWorkAsync(() => batches.InsertAsync(new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "rolled.xlsx", dryRun: false)
            .Complete(1, 1, 0, 0, 0, 0, From, To).MarkRolledBack(), autoSave: true));

        var result = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));

        result.Succeeded.ShouldBe(3); result.Skipped.ShouldBe(2);
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, From, To))).Select(d => d.Date).ShouldBe(new[] { From, From.AddDays(1), From.AddDays(2) });
    }

    [Fact]
    public async Task Per_Employee_Punch_End_Extends_Only_That_Employee_And_Stale_Rows_Of_Others_Are_Cleared()
    {
        var other = AttendanceTestData.EmployeeBId;
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "FX5-" + Guid.NewGuid().ToString("N")[..6], "FX5", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(17, 30, 0)) }, 0, 0);
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G-" + Guid.NewGuid().ToString("N")[..6], "G", WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) }, 72);
        await WithUnitOfWorkAsync(async () =>
        {
            await _shifts.InsertAsync(shift); await _groups.InsertAsync(group);
            foreach (var id in new[] { Emp, other })
                await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, id, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null));
        });
        await WithUnitOfWorkAsync(() => _schedules.GenerateAsync(new[] { Emp, other }, From, To));
        // 两人都先算满一周，日结果落库
        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(other, From, To, null));
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(other, From, To))).Count.ShouldBe(5);

        // 文件批次只到周三；A 另有按人同步批次一直到周五，B 没有
        var batches = GetRequiredService<IImportBatchRepository>();
        await WithUnitOfWorkAsync(() => batches.InsertAsync(new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "punch.xlsx", dryRun: false)
            .Complete(1, 1, 0, 0, 0, 0, From, From.AddDays(2)), autoSave: true));
        await WithUnitOfWorkAsync(() => batches.InsertAsync(new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "sync-a", dryRun: false, ImportBatchOrigin.Sync, Guid.NewGuid(), Emp)
            .Complete(1, 1, 0, 0, 0, 0, From, To), autoSave: true));

        var a = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        var b = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(other, From, To, null));

        a.Succeeded.ShouldBe(5); a.Skipped.ShouldBe(0);
        // A 越过文件终点的两天照常核算：没有打卡就是旷工
        var aDays = await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, From, To));
        aDays.Count.ShouldBe(5);
        aDays.Where(d => d.Date > From.AddDays(2)).ShouldAllBe(d => d.Figures.AbsentMinutes > 0);
        // B 没有自己的终点：周三之后既不核算，旧结果也被清掉，A 的同步批次不能替 B 判旷工
        b.Succeeded.ShouldBe(3); b.Skipped.ShouldBe(2);
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(other, From, To))).Select(d => d.Date).ShouldBe(new[] { From, From.AddDays(1), From.AddDays(2) });
    }

    [Fact]
    public async Task Removes_Day_Rows_Whose_Schedule_Rows_Are_Gone()
    {
        await SeedFx4WeekAsync();
        (await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null))).Succeeded.ShouldBe(5);

        // 入职日期后补、分配缩短之类会让排班行消失；旧的日结果不能留下来当异常
        var scheduleRepository = GetRequiredService<IEmployeeDayScheduleRepository>();
        await WithUnitOfWorkAsync(() => scheduleRepository.DeleteRangeAsync(Emp, From, From.AddDays(1)));
        var result = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        result.Succeeded.ShouldBe(3); result.Skipped.ShouldBe(2);
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, From, To))).Select(d => d.Date).ShouldBe(new[] { From.AddDays(2), From.AddDays(3), From.AddDays(4) });

        // 区间内一行排班都没有时同样清理
        await WithUnitOfWorkAsync(() => scheduleRepository.DeleteRangeAsync(Emp, From, To));
        (await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null))).Skipped.ShouldBe(5);
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, From, To))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Should_Calculate_Week_With_Flags_Skip_Unfinished_Days_And_Be_Idempotent()
    {
        await SeedFx4WeekAsync();
        await PunchAsync(5, "07:58", "11:51", "13:19", "17:31");   // 正常
        await PunchAsync(6, "08:20", "11:50", "13:20", "17:30");   // 迟到 20
        await PunchAsync(7, "13:20", "17:30");                     // 上午事假（下面插入）
        await PunchAsync(8, "08:00", "11:50", "13:20");            // 下午缺出卡
        await WithUnitOfWorkAsync(() => _leaves.InsertAsync(new LeaveRequest(Guid.NewGuid(), null, Emp, "LV-0107", null)
            .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, new DateOnly(2026, 1, 7), new DateOnly(2026, 1, 7), DayPart.Morning, DayPart.Morning, null, null, "0.5天", 0.5m, DurationUnit.Days)));

        var result = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        result.Succeeded.ShouldBe(5); result.Failed.ShouldBe(0); result.Skipped.ShouldBe(0); result.Changed.ShouldBe(5);

        var days = await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, From, To));
        days.Count.ShouldBe(5);
        days[0].Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); days[0].Figures.TotalWorkMinutes.ShouldBe(480); days[0].ScheduleVersion.ShouldBe(1);
        days[1].Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Late); days[1].Figures.LateMinutes.ShouldBe(20);
        // 未配置事假口径：上午段 08:00–11:50 的 230 分钟原样计入，不取整
        days[2].Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); days[2].Figures.LeaveMinutes.ShouldBe(230); days[2].AppliedRequests.Count.ShouldBe(1);
        days[2].Warnings.ShouldContain(w => w.Code == WarningCodes.PolicyMissing);
        days[3].Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.MissingCheckOut); days[3].Segments[1].CheckOutUtc.ShouldBeNull();
        days[4].Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Absent); days[4].Figures.AbsentMinutes.ShouldBe(480);

        var again = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        again.Succeeded.ShouldBe(5); again.Changed.ShouldBe(0);

        // 测试时钟为 2026-01-15：01-14 窗口已结束可算，01-15/01-16 窗口未结束跳过；01-17/18 为休息日（自然日窗口，18 日未结束）
        var tail = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, new DateOnly(2026, 1, 14), new DateOnly(2026, 1, 16), null));
        tail.Succeeded.ShouldBe(1); tail.Skipped.ShouldBe(2);
    }

    [Fact]
    public async Task Should_Skip_Days_Without_Schedule_And_Record_Failed_Days()
    {
        var groupId = await SeedFx4WeekAsync();
        var noSchedule = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(AttendanceTestData.EmployeeBId, From, To, null));
        noSchedule.Skipped.ShouldBe(5); noSchedule.Succeeded.ShouldBe(0);

        // 排班引用的班次被删除 → 单日失败但其余日照算
        var group = await WithUnitOfWorkAsync(() => _groups.GetAsync(groupId));
        await WithUnitOfWorkAsync(() => _shifts.DeleteAsync(group.WorkPattern.DefaultShiftId!.Value));
        var result = await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        result.Failed.ShouldBe(5); result.Succeeded.ShouldBe(0);
        result.FailedItems.ShouldAllBe(f => f.ErrorCode == AttendanceErrorCodes.ShiftNotFound);
        result.FailedItems.Select(f => f.Date).ShouldBe(new[] { From, From.AddDays(1), From.AddDays(2), From.AddDays(3), From.AddDays(4) });
    }

    [Fact]
    public async Task Requests_And_Makeups_Submitted_After_The_Configured_Cutoff_Are_Not_Applied()
    {
        await SeedFx4WeekAsync();
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcMakeupAcceptanceDays, "3");
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcRequestAcceptanceDays, "3");
        var jan7 = new DateOnly(2026, 1, 7);
        // 周期 2026-01 结束后 3 天，截止为当地 2026-02-04 00:00；提交时刻恰好落在截止
        var submitted = LocalUtc(new DateOnly(2026, 2, 4), "00:00");
        var approved = LocalUtc(new DateOnly(2026, 2, 4), "08:00");
        var makeupPunchTime = L(6, "17:30");
        await PunchAsync(6, "08:00", "11:50", "13:20");
        await WithUnitOfWorkAsync(async () =>
        {
            await _punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, Emp, makeupPunchTime, PunchSource.Makeup, PunchKind.Normal, "zhangsan|2026-01-06 17:30", null, null));
            var makeup = new MakeupRequest(Guid.NewGuid(), null, Emp, "MK-0106", null).SetDetails(Jan6, PunchType.CheckOut, "下班-未打卡", makeupPunchTime);
            makeup.SetApprovalInfo(submitted, approved, null, null);
            await _makeups.InsertAsync(makeup);
            var leave = new LeaveRequest(Guid.NewGuid(), null, Emp, "LV-0107", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, jan7, jan7, DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1m, DurationUnit.Days);
            leave.SetApprovalInfo(submitted, approved, null, null);
            await _leaves.InsertAsync(leave);
        });

        (await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null))).Succeeded.ShouldBe(5);
        var makeupDay = await DayAsync(Jan6);
        makeupDay.Warnings.ShouldContain(w => w.Code == WarningCodes.MakeupExpired);
        makeupDay.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.MissingCheckOut);
        var leaveDay = await DayAsync(jan7);
        leaveDay.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.Absent);
        leaveDay.Figures.LeaveMinutes.ShouldBe(0);
        leaveDay.Warnings.ShouldContain(w => w.Code == WarningCodes.RequestExpired);

        // 设置清空即不设截止
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcMakeupAcceptanceDays, "");
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcRequestAcceptanceDays, "");
        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        makeupDay = await DayAsync(Jan6);
        makeupDay.Warnings.ShouldNotContain(w => w.Code == WarningCodes.MakeupExpired);
        makeupDay.Figures.IssueFlags.ShouldNotHaveFlag(AttendanceIssueFlags.MissingCheckOut);
        leaveDay = await DayAsync(jan7);
        leaveDay.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        leaveDay.Warnings.ShouldNotContain(w => w.Code == WarningCodes.RequestExpired);
    }

    [Fact]
    public async Task Segment_With_One_Punch_Counts_Work_Only_When_The_Tenant_Setting_Is_On()
    {
        await SeedFx4WeekAsync();
        // 上午齐全，下午只有上班卡
        await PunchAsync(6, "08:00", "11:50", "13:20");

        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, Jan6, Jan6, null));
        (await DayAsync(Jan6)).Figures.TotalWorkMinutes.ShouldBe(230);

        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcSegmentWorkByOnePunch, "true");
        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, Jan6, Jan6, null));
        var day = await DayAsync(Jan6);
        day.Figures.TotalWorkMinutes.ShouldBe(480);
        day.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.MissingCheckOut);
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcSegmentWorkByOnePunch, "false");
    }

    [Fact]
    public async Task An_Overdue_Makeup_On_The_Previous_Evening_Does_Not_Pair_With_The_Next_Mornings_Punch()
    {
        await SeedFx4WeekAsync();
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcMakeupAcceptanceDays, "3");
        var jan7 = new DateOnly(2026, 1, 7);
        var eveningMakeup = new PunchRecord(Guid.NewGuid(), null, Emp, L(6, "19:40"), PunchSource.Makeup, PunchKind.Normal, "zhangsan|2026-01-06 19:40", null, null);
        await WithUnitOfWorkAsync(async () =>
        {
            await _punches.InsertAsync(eveningMakeup);
            var makeup = new MakeupRequest(Guid.NewGuid(), null, Emp, "MK-0106N", null).SetDetails(Jan6, PunchType.CheckIn, "上班-未打卡", eveningMakeup.PunchTimeUtc).LinkPunch(eveningMakeup.Id);
            makeup.SetApprovalInfo(LocalUtc(new DateOnly(2026, 2, 5), "09:00"), LocalUtc(new DateOnly(2026, 2, 5), "10:00"), null, null);
            await _makeups.InsertAsync(makeup);
            await _punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, Emp, L(7, "08:07"), PunchSource.WeCom, PunchKind.Normal, "zhangsan|2026-01-07 08:07", null, null)
                .SetWeComMarks(PunchType.CheckOut, WeComPunchMark.None));
        });

        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, jan7, jan7, null));

        // 补卡超期不算数，08:07 这张下班卡没有可配的上班卡，不拿来判排白打夜
        (await DayAsync(jan7)).Figures.IssueFlags.ShouldNotHaveFlag(AttendanceIssueFlags.ShiftMismatch);
    }

    /// <summary>HR 补卡时选的上 / 下班与企微补卡单的类型同等对待：夜里上班、次日早上补一张下班卡，白班日把它挑作上班卡时据此判班次与打卡不符；没选类型的补卡不参与判定。</summary>
    [Theory]
    [InlineData(PunchType.CheckOut, true)]
    [InlineData(null, false)]
    public async Task Hr_Added_Punch_Side_Feeds_Shift_Mismatch_Detection(PunchType? side, bool expectMismatch)
    {
        await SeedFx4WeekAsync();
        var jan7 = new DateOnly(2026, 1, 7);
        await WithUnitOfWorkAsync(() => _punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, Emp, L(6, "19:40"), PunchSource.WeCom, PunchKind.Normal, "zhangsan|2026-01-06 19:40", null, null)
            .SetWeComMarks(PunchType.CheckIn, WeComPunchMark.None)));
        await WithUnitOfWorkAsync(() => GetRequiredService<CorrectionManager>().CreateAsync(
            new CorrectionDraft(Emp, jan7, jan7, new AddPunchPayload(LocalUtc(jan7, "08:07"), PunchKind.Normal, true, side), "设备故障，HR 认定补卡"),
            Array.Empty<CorrectionAttachmentSource>()));

        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, jan7, jan7, null));

        (await DayAsync(jan7)).Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBe(expectMismatch);
    }

    /// <summary>与 SeedFx4WeekAsync 同形态，但落在 2025-11（都是工作日）供入职豁免用例摆入职/返聘日期，测试时钟固定 2026-01-15，窗口已结束可算。</summary>
    private async Task SeedNovemberWeeksAsync(DateOnly from, DateOnly to)
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "FX2-" + Guid.NewGuid().ToString("N")[..6], "FX2", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(17, 30, 0)) }, 0, 0);
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G-" + Guid.NewGuid().ToString("N")[..6], "G", WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) });
        await WithUnitOfWorkAsync(async () =>
        {
            await _shifts.InsertAsync(shift); await _groups.InsertAsync(group);
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, from, null, AssignmentSource.Manual, null));
        });
        await WithUnitOfWorkAsync(() => _schedules.GenerateAsync(new[] { Emp }, from, to));
    }

    [Fact]
    public async Task Hire_Day_Exemption_Follows_The_Setting_And_Covers_Both_Hire_And_Rehire_Dates()
    {
        var hireDate = new DateOnly(2025, 11, 10);
        var nextDay = new DateOnly(2025, 11, 11);
        var rehiredOn = new DateOnly(2025, 11, 20);
        var from = hireDate; var to = rehiredOn;
        await SeedNovemberWeeksAsync(from, to);

        var employees = GetRequiredService<IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () => { var e = await employees.GetAsync(Emp); e.CorrectHireDate(hireDate); await employees.UpdateAsync(e); });

        // 设置开启（默认值）：入职当天不判旷工，次日照常判
        (await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, from, to, null))).Succeeded.ShouldBeGreaterThan(0);
        var days = await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, from, to));
        var hireDay = days.Single(d => d.Date == hireDate);
        hireDay.HireDayExempt.ShouldBeTrue();
        hireDay.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        var followingDay = days.Single(d => d.Date == nextDay);
        followingDay.HireDayExempt.ShouldBeFalse();
        followingDay.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.Absent);

        // 设置关闭：入职当天照常判旷工
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcExemptHireDate, "false");
        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, from, to, null));
        var hireDayDisabled = (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, from, to))).Single(d => d.Date == hireDate);
        hireDayDisabled.HireDayExempt.ShouldBeFalse();
        hireDayDisabled.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.Absent);
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcExemptHireDate, "true");

        // 返聘：返聘追加一段任职，返聘日按新一段的入职日豁免
        await WithUnitOfWorkAsync(async () =>
        {
            var e = await employees.GetAsync(Emp);
            e.Terminate(hireDate.AddDays(3));
            e.Rehire(rehiredOn);
            await employees.UpdateAsync(e);
        });
        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, from, to, null));
        var rehireDay = (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, from, to))).Single(d => d.Date == rehiredOn);
        rehireDay.HireDayExempt.ShouldBeTrue();
        rehireDay.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);

        // 多段任职：返聘后第一段的入职日照样豁免
        var firstHireDay = (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, from, to))).Single(d => d.Date == hireDate);
        firstHireDay.HireDayExempt.ShouldBeTrue();
    }

    [Fact]
    public async Task Leave_Day_Exemption_Is_Off_By_Default_And_Covers_The_Leave_Date_Once_Turned_On()
    {
        var from = new DateOnly(2025, 11, 10);
        var leaveDate = new DateOnly(2025, 11, 12);
        await SeedNovemberWeeksAsync(from, leaveDate);

        var employees = GetRequiredService<IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var e = await employees.GetAsync(Emp);
            e.CorrectHireDate(new DateOnly(2025, 1, 1));
            e.Terminate(leaveDate);
            await employees.UpdateAsync(e);
        });

        // 默认关闭：离职当天照常判旷工
        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, from, leaveDate, null));
        var off = (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, from, leaveDate))).Single(d => d.Date == leaveDate);
        off.LeaveDayExempt.ShouldBeFalse();
        off.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.Absent);

        // 开启：离职当天不判旷工，前一天照常判
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcExemptLeaveDate, "true");
        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, from, leaveDate, null));
        var days = await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, from, leaveDate));
        var on = days.Single(d => d.Date == leaveDate);
        on.LeaveDayExempt.ShouldBeTrue();
        on.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        days.Single(d => d.Date == leaveDate.AddDays(-1)).Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.Absent);
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcExemptLeaveDate, "false");
    }

    [Fact]
    public async Task Hire_Day_Exemption_Coexists_With_A_Correction_And_Keeps_Its_CorrectionId()
    {
        var hireDate = new DateOnly(2025, 11, 10);
        var to = hireDate.AddDays(4);
        await SeedNovemberWeeksAsync(hireDate, to);
        // 迟到 20 分钟，不缺卡也不旷工
        await WithUnitOfWorkAsync(async () =>
        {
            await _punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, Emp, LocalUtc(hireDate, "08:20"), PunchSource.WeCom, PunchKind.Normal, "zhangsan|2025-11-10 08:20", null, null));
            await _punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, Emp, LocalUtc(hireDate, "17:30"), PunchSource.WeCom, PunchKind.Normal, "zhangsan|2025-11-10 17:30", null, null));
        });

        var employees = GetRequiredService<IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () => { var e = await employees.GetAsync(Emp); e.CorrectHireDate(hireDate); await employees.UpdateAsync(e); });

        var corrections = GetRequiredService<ICorrectionRepository>();
        var correction = new AttendanceCorrection(Guid.NewGuid(), null, Emp, hireDate, hireDate, new ExcuseDayPayload(AttendanceIssueFlags.Late), "入职当天纠正迟到判定");
        await WithUnitOfWorkAsync(() => corrections.InsertAsync(correction));

        (await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, hireDate, to, null))).Succeeded.ShouldBeGreaterThan(0);
        var day = (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, hireDate, to))).Single(d => d.Date == hireDate);

        day.HireDayExempt.ShouldBeTrue();
        day.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        day.CorrectionId.ShouldBe(correction.Id);
    }

    private static readonly DateOnly Jan6 = new(2026, 1, 6);

    private Task<AttendanceDay> DayAsync(DateOnly date) =>
        WithUnitOfWorkAsync(async () => (await _days.GetListAsync(Emp, From, To.AddDays(1))).Single(d => d.Date == date));

    private Task<AttendanceCorrection> AddPunchCorrectionAsync(DateOnly date, string hhmm, bool count) =>
        WithUnitOfWorkAsync(() => GetRequiredService<CorrectionManager>().CreateAsync(
            new CorrectionDraft(Emp, date, date, new AddPunchPayload(LocalUtc(date, hhmm), PunchKind.Normal, count), "设备故障，HR 认定补卡"),
            Array.Empty<CorrectionAttachmentSource>()));

    [Fact]
    public async Task Makeup_Count_Counts_Approved_WeCom_Makeups_And_Live_Counted_Correction_Punches()
    {
        await SeedFx4WeekAsync();
        DateOnly jan7 = new(2026, 1, 7), jan8 = new(2026, 1, 8), jan9 = new(2026, 1, 9);
        await PunchAsync(6, "08:00", "11:50", "13:20", "17:30");
        foreach (var day in new[] { 7, 8, 9 }) await PunchAsync(day, "11:50", "13:20", "17:30");
        await WithUnitOfWorkAsync(async () =>
        {
            await _makeups.InsertAsync(new MakeupRequest(Guid.NewGuid(), null, Emp, "MK-A", null).SetDetails(Jan6, PunchType.CheckIn, "上班-未打卡", L(6, "08:00")));
            await _makeups.InsertAsync(new MakeupRequest(Guid.NewGuid(), null, Emp, "MK-B", null).SetDetails(Jan6, PunchType.CheckOut, "下班-未打卡", L(6, "17:30")));
            var rejected = new MakeupRequest(Guid.NewGuid(), null, Emp, "MK-C", null).SetDetails(Jan6, PunchType.CheckIn, "上班-未打卡", L(6, "13:20"));
            rejected.SetStatus(ImportedRequestStatus.Rejected);
            await _makeups.InsertAsync(rejected);
        });
        var counted = await AddPunchCorrectionAsync(jan7, "08:00", count: true);
        await AddPunchCorrectionAsync(jan8, "08:00", count: false);
        var voided = await AddPunchCorrectionAsync(jan9, "08:00", count: true);
        await WithUnitOfWorkAsync(() => GetRequiredService<CorrectionManager>().CreateAsync(
            new CorrectionDraft(Emp, jan9, jan9, new VoidPunchPayload(voided.DerivedPunchId!.Value, null, LocalUtc(jan9, "08:00")), "补卡时间填错作废"),
            Array.Empty<CorrectionAttachmentSource>()));

        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        (await DayAsync(Jan6)).MakeupCount.ShouldBe(2);
        (await DayAsync(jan7)).MakeupCount.ShouldBe(1);
        (await DayAsync(jan8)).MakeupCount.ShouldBe(0);
        (await DayAsync(jan9)).MakeupCount.ShouldBe(0);

        await WithUnitOfWorkAsync(async () =>
        {
            var correction = await GetRequiredService<ICorrectionRepository>().GetAsync(counted.Id);
            await GetRequiredService<CorrectionManager>().RevokeAsync(correction, null, "补错了日期重新补");
        });
        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        (await DayAsync(jan7)).MakeupCount.ShouldBe(0);
    }

    private async Task SeedNightWeekAsync()
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "NT-" + Guid.NewGuid().ToString("N")[..6], "夜班",
            new[] { new CheckInSegment(0, TimeSpan.FromHours(20), TimeSpan.FromHours(24)), new CheckInSegment(1, TimeSpan.FromHours(28), TimeSpan.FromHours(32)) }, 0, 0);
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G-" + Guid.NewGuid().ToString("N")[..6], "G", WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) },
            72);
        await WithUnitOfWorkAsync(async () =>
        {
            await _shifts.InsertAsync(shift); await _groups.InsertAsync(group);
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null));
        });
        await WithUnitOfWorkAsync(() => _schedules.GenerateAsync(new[] { Emp }, From, To.AddDays(7)));
    }

    [Fact]
    public async Task Creating_A_Night_Shift_Makeup_Correction_Recalculates_The_Previous_Day()
    {
        await SeedNightWeekAsync();
        await PunchAsync(6, "20:00", "23:59");
        await WithUnitOfWorkAsync(() => _manager.CalculateEmployeeAsync(Emp, From, To, null));
        (await DayAsync(Jan6)).MakeupCount.ShouldBe(0);

        var jan7 = new DateOnly(2026, 1, 7);
        await AddPunchCorrectionAsync(jan7, "05:59", count: true);

        (await DayAsync(Jan6)).MakeupCount.ShouldBe(1);
        (await DayAsync(jan7)).MakeupCount.ShouldBe(0);
    }
}

using JcStack.Attendance.Import;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.SettingManagement;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Settlement;

public class PeriodManager_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly PeriodManager _periods;
    private readonly IAttendancePeriodRepository _periodRepo;
    private readonly IEmployeePeriodSummaryRepository _summaries;
    private readonly AttendanceDayManager _days;
    private readonly RecalculationRunManager _runs;
    private readonly IRecalculationRunRepository _runRepo;
    private readonly ScheduleManager _schedules;
    private readonly IShiftRepository _shifts; private readonly IAttendanceGroupRepository _groups; private readonly IEmployeeAssignmentRepository _assignments; private readonly IPunchRecordRepository _punches;
    private readonly IAttendanceDayRepository _dayRows;
    private static readonly Guid Emp = AttendanceTestData.EmployeeAId;

    public PeriodManager_Tests()
    {
        _periods = GetRequiredService<PeriodManager>(); _periodRepo = GetRequiredService<IAttendancePeriodRepository>(); _summaries = GetRequiredService<IEmployeePeriodSummaryRepository>();
        _days = GetRequiredService<AttendanceDayManager>(); _runs = GetRequiredService<RecalculationRunManager>(); _runRepo = GetRequiredService<IRecalculationRunRepository>(); _schedules = GetRequiredService<ScheduleManager>();
        _shifts = GetRequiredService<IShiftRepository>(); _groups = GetRequiredService<IAttendanceGroupRepository>(); _assignments = GetRequiredService<IEmployeeAssignmentRepository>(); _punches = GetRequiredService<IPunchRecordRepository>();
        _dayRows = GetRequiredService<IAttendanceDayRepository>();
    }

    private static DateTime L(DateOnly d, string hhmm) => d.ToDateTime(TimeOnly.Parse(hhmm), DateTimeKind.Utc).AddHours(-8);

    /// <summary>2025-12-01 起分配到 FX4 单休组，排班生成到 2026-01-31。</summary>
    private async Task<Guid> SeedAsync()
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "FX4-" + Guid.NewGuid().ToString("N")[..6], "FX4", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(11, 50, 0)), new CheckInSegment(1, new TimeSpan(13, 20, 0), new TimeSpan(17, 30, 0)) }, 0, 0);
        Guid? s = shift.Id;
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G-" + Guid.NewGuid().ToString("N")[..6], "G", WorkPattern.Weekly(s!.Value, new[] { DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) });
        await WithUnitOfWorkAsync(async () =>
        {
            await _shifts.InsertAsync(shift); await _groups.InsertAsync(group);
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, new DateOnly(2025, 12, 1), null, AssignmentSource.Manual, null));
        });
        await WithUnitOfWorkAsync(() => _schedules.GenerateAsync(new[] { Emp }, new DateOnly(2025, 12, 1), new DateOnly(2026, 1, 31)));
        // 12 月每个工作日正常四卡，12-15 迟到 20 分钟
        await WithUnitOfWorkAsync(async () =>
        {
            for (var d = new DateOnly(2025, 12, 1); d <= new DateOnly(2025, 12, 31); d = d.AddDays(1))
            {
                if (d.DayOfWeek == DayOfWeek.Sunday) continue;
                foreach (var t in new[] { d.Day == 15 ? "08:20" : "07:58", "11:51", "13:19", "17:31" })
                    await _punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, Emp, L(d, t), PunchSource.WeCom, PunchKind.Normal, $"zhangsan|{d:yyyy-MM-dd} {t}", null, null));
            }
        });
        return group.Id;
    }

    private Task SetModeAsync(Guid groupId, SettlementMode mode) => WithUnitOfWorkAsync(async () =>
    {
        var g = await _groups.GetAsync(groupId); g.SetSettlementMode(mode); await _groups.UpdateAsync(g);
    });

    private static OvertimeRule[] NewRules() => new[]
    {
        new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null),
        new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null),
        new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null)
    };

    [Fact]
    public async Task Manual_Settlement_Employee_Gets_A_Zeroed_Manual_Row_And_Recovers_When_Switched_Back()
    {
        var groupId = await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");

        await SetModeAsync(groupId, SettlementMode.Manual);
        await WithUnitOfWorkAsync(() => _days.CalculateEmployeeAsync(Emp, dec.DateFrom, dec.DateTo, null));
        await WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id)));
        var row = (await WithUnitOfWorkAsync(() => _summaries.GetListByPeriodAsync(dec.Id))).Single(s => s.EmployeeId == Emp);
        row.SettlementMode.ShouldBe(SettlementMode.Manual); row.Figures.ScheduledDays.ShouldBe(0); row.Figures.LateMinutes.ShouldBe(0); row.LeaveByType.ShouldBeEmpty();

        await SetModeAsync(groupId, SettlementMode.System);
        await WithUnitOfWorkAsync(() => _days.CalculateEmployeeAsync(Emp, dec.DateFrom, dec.DateTo, null));
        await WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id)));
        row = (await WithUnitOfWorkAsync(() => _summaries.GetListByPeriodAsync(dec.Id))).Single(s => s.EmployeeId == Emp);
        row.SettlementMode.ShouldBe(SettlementMode.System); row.Figures.ScheduledDays.ShouldBeGreaterThan(0); row.Figures.LateMinutes.ShouldBe(20);
    }

    [Fact]
    public async Task A_Period_With_Any_Manual_Day_Is_Manual_For_The_Whole_Row()
    {
        var systemGroupId = await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");

        // 12-16 起换到人工核算组：上半月系统、下半月人工——一行工资不能一半机器一半人工，整月按人工
        var manualGroupId = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            var sys = await _groups.GetAsync(systemGroupId);
            var manual = new AttendanceGroup(manualGroupId, null, "M-" + Guid.NewGuid().ToString("N")[..6], "M",
                WorkPattern.Weekly(sys.WorkPattern.ShiftId!.Value, sys.WorkPattern.RestDays), NewRules()).SetSettlementMode(SettlementMode.Manual);
            await _groups.InsertAsync(manual);
            var current = (await _assignments.GetListByEmployeeAsync(Emp)).Single();
            current.Close(new DateOnly(2025, 12, 15)); await _assignments.UpdateAsync(current);
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, Emp, manualGroupId, new DateOnly(2025, 12, 16), null, AssignmentSource.Manual, null));
        });
        await WithUnitOfWorkAsync(() => _schedules.GenerateAsync(new[] { Emp }, dec.DateFrom, dec.DateTo));
        await WithUnitOfWorkAsync(() => _days.CalculateEmployeeAsync(Emp, dec.DateFrom, dec.DateTo, null));
        await WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id)));

        var row = (await WithUnitOfWorkAsync(() => _summaries.GetListByPeriodAsync(dec.Id))).Single(s => s.EmployeeId == Emp);
        row.SettlementMode.ShouldBe(SettlementMode.Manual); row.Figures.ScheduledDays.ShouldBe(0);
        // 上半月的日结果仍在（系统组），下半月没有（人工组）
        var days = await WithUnitOfWorkAsync(() => _dayRows.GetListAsync(Emp, dec.DateFrom, dec.DateTo));
        days.ShouldNotBeEmpty(); days.ShouldAllBe(d => d.Date <= new DateOnly(2025, 12, 15));
    }

    [Fact]
    public async Task Presumed_Present_Row_Is_Full_Attendance_With_Numbers_Filled()
    {
        var groupId = await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");
        await SetModeAsync(groupId, SettlementMode.PresumedPresent);
        await WithUnitOfWorkAsync(() => _days.CalculateEmployeeAsync(Emp, dec.DateFrom, dec.DateTo, null));
        await WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id)));

        var row = (await WithUnitOfWorkAsync(() => _summaries.GetListByPeriodAsync(dec.Id))).Single(s => s.EmployeeId == Emp);
        row.SettlementMode.ShouldBe(SettlementMode.PresumedPresent);
        row.Figures.ScheduledDays.ShouldBe(27);                 // 2025-12 单休：31 − 4 个周日
        row.Figures.ActualWorkDays.ShouldBe(row.Figures.CalculatedDays);
        row.Figures.LateMinutes.ShouldBe(0);                    // 12-15 的迟到 20 不再判
    }

    [Fact]
    public async Task Switching_From_System_To_Presumed_Mid_Month_Is_A_System_Row_Summed_By_Day()
    {
        var systemGroupId = await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");
        var presumedGroupId = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            var sys = await _groups.GetAsync(systemGroupId);
            await _groups.InsertAsync(new AttendanceGroup(presumedGroupId, null, "P-" + Guid.NewGuid().ToString("N")[..6], "P",
                WorkPattern.Weekly(sys.WorkPattern.ShiftId!.Value, sys.WorkPattern.RestDays), NewRules()).SetSettlementMode(SettlementMode.PresumedPresent));
            var current = (await _assignments.GetListByEmployeeAsync(Emp)).Single();
            current.Close(new DateOnly(2025, 12, 15)); await _assignments.UpdateAsync(current);
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, Emp, presumedGroupId, new DateOnly(2025, 12, 16), null, AssignmentSource.Manual, null));
        });
        await WithUnitOfWorkAsync(() => _schedules.GenerateAsync(new[] { Emp }, dec.DateFrom, dec.DateTo));
        await WithUnitOfWorkAsync(() => _days.CalculateEmployeeAsync(Emp, dec.DateFrom, dec.DateTo, null));
        await WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id)));

        var row = (await WithUnitOfWorkAsync(() => _summaries.GetListByPeriodAsync(dec.Id))).Single(s => s.EmployeeId == Emp);
        row.SettlementMode.ShouldBe(SettlementMode.System);
        row.Figures.LateMinutes.ShouldBe(20);                   // 12-15 仍在系统组
        var days = await WithUnitOfWorkAsync(() => _dayRows.GetListAsync(Emp, dec.DateFrom, dec.DateTo));
        days.Where(d => d.Date >= new DateOnly(2025, 12, 16)).ShouldAllBe(d => d.SettlementMode == SettlementMode.PresumedPresent);
    }

    [Fact]
    public async Task Summary_Rows_Carry_Every_Department_And_The_Group_Covering_Most_Of_The_Period()
    {
        var firstGroupId = await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");

        const string secondName = "后半月组";
        var employees = GetRequiredService<IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var first = await _groups.GetAsync(firstGroupId);
            var second = new AttendanceGroup(Guid.NewGuid(), null, "G2-" + Guid.NewGuid().ToString("N")[..6], secondName,
                WorkPattern.Weekly(first.WorkPattern.ShiftId!.Value, first.WorkPattern.RestDays), NewRules());
            await _groups.InsertAsync(second);
            var current = (await _assignments.GetListByEmployeeAsync(Emp)).Single();
            current.Close(new DateOnly(2025, 12, 15)); await _assignments.UpdateAsync(current);
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, Emp, second.Id, new DateOnly(2025, 12, 16), null, AssignmentSource.Manual, null));
            var employee = await employees.GetAsync(Emp);
            employee.SetDepartments(new[] { (AttendanceTestData.DepartmentChildId, "平台组"), (AttendanceTestData.DepartmentRootId, "研发中心") }, Guid.NewGuid);
            await employees.UpdateAsync(employee);
        });
        await WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id)));

        var row = (await WithUnitOfWorkAsync(() => _summaries.GetListByPeriodAsync(dec.Id))).Single(s => s.EmployeeId == Emp);
        row.DepartmentName.ShouldBe("研发中心/平台组；研发中心");
        row.AttendanceGroupName.ShouldBe(secondName);   // 12-16 起的组覆盖 16 天，多于前一个组的 15 天
    }

    [Fact]
    public async Task Should_Summarize_Close_Guard_And_Reopen()
    {
        await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");
        var jan = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2026-01");

        // 未核算就汇总：应出勤 27（12 月周一至周六），已核算 0
        var first = await WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id)));
        first.Employees.ShouldBe(1); first.UncalculatedDays.ShouldBe(27);

        await WithUnitOfWorkAsync(() => _days.CalculateEmployeeAsync(Emp, dec.DateFrom, dec.DateTo, null));
        var second = await WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id)));
        second.Changed.ShouldBe(1); second.UncalculatedDays.ShouldBe(0);
        var s = await WithUnitOfWorkAsync(() => _summaries.FindAsync(dec.Id, Emp));
        s!.Figures.ScheduledDays.ShouldBe(27); s.Figures.CalculatedDays.ShouldBe(27); s.Figures.LateCount.ShouldBe(1); s.Figures.LateMinutes.ShouldBe(20); s.Figures.ActualWorkDays.ShouldBe(27.00m); s.Figures.IssueDays.ShouldBe(1);
        (await WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id)))).Changed.ShouldBe(0);

        // 1 月未结束（时钟 01-15）
        (await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => _periods.CloseAsync(jan, null)))).Code.ShouldBe(AttendanceErrorCodes.PeriodNotEnded);

        // 12 月有活动 Run 时不能封
        var queued = new RecalculationRun(Guid.NewGuid(), null, dec.DateFrom, dec.DateTo, new[] { Emp }, 31);
        await WithUnitOfWorkAsync(() => _runRepo.InsertAsync(queued));
        (await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(async () => await _periods.CloseAsync(await _periodRepo.GetAsync(dec.Id), null)))).Code.ShouldBe(AttendanceErrorCodes.PeriodRecalculationRunning);
        await WithUnitOfWorkAsync(() => _runRepo.TryAbandonAsync(queued.Id, "test", new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc)));

        var closeOutcome = await WithUnitOfWorkAsync(async () => await _periods.CloseAsync(await _periodRepo.GetAsync(dec.Id), Guid.NewGuid()));
        closeOutcome.Employees.ShouldBe(1);
        var closed = await WithUnitOfWorkAsync(() => _periodRepo.GetAsync(dec.Id));
        closed.IsClosed.ShouldBeTrue(); closed.StandardWorkdayMinutesSnapshot.ShouldBe(480); closed.SummarizedAtUtc.ShouldNotBeNull();

        // 守卫：重算拒绝、跨周期区间封账日跳过、重新汇总拒绝
        (await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => _runs.StartAsync(new DateOnly(2025, 12, 20), new DateOnly(2025, 12, 31), new[] { Emp })))).Code.ShouldBe(AttendanceErrorCodes.PeriodClosed);
        var cross = await WithUnitOfWorkAsync(() => _days.CalculateEmployeeAsync(Emp, new DateOnly(2025, 12, 29), new DateOnly(2026, 1, 3), null));
        cross.Skipped.ShouldBe(3); cross.Succeeded.ShouldBe(3);   // 12-29..31 封账跳过；01-01..03 照算
        (await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id))))).Code.ShouldBe(AttendanceErrorCodes.PeriodClosed);
        (await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(async () => await _periods.CloseAsync(await _periodRepo.GetAsync(dec.Id), null)))).Code.ShouldBe(AttendanceErrorCodes.PeriodAlreadyClosed);

        // 重开后可汇总、可再封
        await WithUnitOfWorkAsync(async () => await _periods.ReopenAsync(await _periodRepo.GetAsync(dec.Id), Guid.NewGuid(), "补 12 月请假"));
        (await WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id)))).Employees.ShouldBe(1);
        await WithUnitOfWorkAsync(async () => await _periods.CloseAsync(await _periodRepo.GetAsync(dec.Id), null));
        (await WithUnitOfWorkAsync(() => _periodRepo.GetAsync(dec.Id))).Status.ShouldBe(PeriodStatus.Closed);
    }

    /// <summary>测试里的作业管理器是即时执行的，排队中的作业只能直接写进作业存储。</summary>
    private async Task QueueRegenerationAsync(DateOnly from, DateOnly to)
    {
        var args = new RegenerateScheduleArgs(null, null, from, to);
        await GetRequiredService<IBackgroundJobStore>().InsertAsync(new BackgroundJobInfo
        {
            Id = Guid.NewGuid(),
            ApplicationName = GetRequiredService<IOptions<AbpBackgroundJobWorkerOptions>>().Value.ApplicationName,
            JobName = BackgroundJobNameAttribute.GetName<RegenerateScheduleArgs>(),
            JobArgs = GetRequiredService<IBackgroundJobSerializer>().Serialize(args)
        });
    }

    [Fact]
    public async Task Close_Is_Refused_While_A_Schedule_Regeneration_Covering_The_Period_Is_Still_Queued()
    {
        // 封账定格汇总；排队中的重排跑起来会被封账逐日跳过，那个月就永远停在改配置之前的排班上
        await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");
        await QueueRegenerationAsync(new DateOnly(2025, 12, 20), new DateOnly(2026, 1, 31));

        var ex = await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(async () => await _periods.CloseAsync(await _periodRepo.GetAsync(dec.Id), null)));
        ex.Code.ShouldBe(AttendanceErrorCodes.PeriodRegenerationPending);
    }

    [Theory]
    // 导过别的月份、唯独 12 月没有：入职离职还没定，不能封账
    [InlineData("2025-11-01", true)]
    // 12 月的花名册在：放行
    [InlineData("2025-12-01", false)]
    public async Task Close_Is_Refused_Until_The_Months_Roster_Is_Imported(string rosterMonth, bool refused)
    {
        await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");
        var month = DateOnly.Parse(rosterMonth);
        await WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().InsertAsync(
            new ImportBatch(Guid.NewGuid(), null, ImportKind.HrRoster, "roster.xlsx", dryRun: false)
                .Complete(1, 1, 0, 0, 0, 0, month, month.AddMonths(1).AddDays(-1))));

        Task Close() => WithUnitOfWorkAsync(async () => await _periods.CloseAsync(await _periodRepo.GetAsync(dec.Id), null));

        if (refused)
        {
            var ex = await Should.ThrowAsync<BusinessException>(Close);
            ex.Code.ShouldBe(AttendanceErrorCodes.PeriodRosterMissing);
            ex.Data["Months"].ShouldBe("2025-12");
        }
        else
        {
            await Close();
            (await WithUnitOfWorkAsync(() => _periodRepo.GetAsync(dec.Id))).IsClosed.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task GetCloseBlockersAsync_Lists_Every_Blocker_In_Order()
    {
        await SeedAsync();
        var jan = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2026-01");   // 时钟 01-15，1 月未结束
        var run = new RecalculationRun(Guid.NewGuid(), null, jan.DateFrom, jan.DateTo, new[] { Emp }, 31);
        await WithUnitOfWorkAsync(() => _runRepo.InsertAsync(run));
        await QueueRegenerationAsync(jan.DateFrom, jan.DateTo);

        var blockers = await WithUnitOfWorkAsync(() => _periods.GetCloseBlockersAsync(jan));

        blockers.Select(b => b.Kind).ShouldBe(new[] { PeriodCloseBlocker.NotEnded, PeriodCloseBlocker.RecalculationRunning, PeriodCloseBlocker.RegenerationPending });
        blockers.Single(b => b.Kind == PeriodCloseBlocker.RecalculationRunning).RunId.ShouldBe(run.Id);
    }

    [Fact]
    public async Task GetCloseBlockersAsync_Is_Empty_For_An_Ended_Idle_Period_And_Starts_With_AlreadyClosed_Once_Closed()
    {
        await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");

        (await WithUnitOfWorkAsync(() => _periods.GetCloseBlockersAsync(dec))).ShouldBeEmpty();

        await WithUnitOfWorkAsync(async () => await _periods.CloseAsync(await _periodRepo.GetAsync(dec.Id), null));
        var blockers = await WithUnitOfWorkAsync(async () => await _periods.GetCloseBlockersAsync(await _periodRepo.GetAsync(dec.Id)));

        blockers[0].Kind.ShouldBe(PeriodCloseBlocker.AlreadyClosed);
    }

    [Fact]
    public async Task Should_Clamp_Newly_Derived_Period_To_Avoid_Overlap_After_Start_Day_Change()
    {
        // 2026-01、2026-02 已按起始日=1 派生存在；时钟冻结在 2026-01-15，起始日改小于等于 15 才会让下一派生周期越过 2026-02
        var jan = new AttendancePeriod(Guid.NewGuid(), null, "2026-01", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));
        var feb = new AttendancePeriod(Guid.NewGuid(), null, "2026-02", new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28));
        await WithUnitOfWorkAsync(async () => { await _periodRepo.InsertAsync(jan); await _periodRepo.InsertAsync(feb); });

        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.PeriodStartDay, "10");
        var periods = await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync());

        periods.Count.ShouldBe(3);
        periods.Single(p => p.Code == "2026-01").DateFrom.ShouldBe(new DateOnly(2026, 1, 1));
        periods.Single(p => p.Code == "2026-01").DateTo.ShouldBe(new DateOnly(2026, 1, 31));
        periods.Single(p => p.Code == "2026-02").DateFrom.ShouldBe(new DateOnly(2026, 2, 1));
        periods.Single(p => p.Code == "2026-02").DateTo.ShouldBe(new DateOnly(2026, 2, 28));
        var mar = periods.Single(p => p.Code == "2026-03");
        mar.DateFrom.ShouldBe(new DateOnly(2026, 3, 1));   // 未裁剪本应从 2026-02-10 起，与已存在的 2026-02（到 02-28）重叠
        mar.DateTo.ShouldBe(new DateOnly(2026, 3, 9));

        var ordered = periods.OrderBy(p => p.DateFrom).ToList();
        for (var i = 1; i < ordered.Count; i++) ordered[i].DateFrom.ShouldBeGreaterThan(ordered[i - 1].DateTo);
    }

    [Fact]
    public async Task CloseAsync_Rejects_When_The_Settlement_Lock_Is_Busy()
    {
        await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");
        GetRequiredService<ISettlementLock>().TryAcquireAsync(Arg.Any<CancellationToken>()).Returns(false);

        var ex = await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(async () => await _periods.CloseAsync(await _periodRepo.GetAsync(dec.Id), null)));

        ex.Code.ShouldBe(AttendanceErrorCodes.SettlementBusy);
        (await WithUnitOfWorkAsync(() => _periodRepo.GetAsync(dec.Id))).IsClosed.ShouldBeFalse();
    }

    [Fact]
    public async Task Summarizing_Deletes_Rows_Without_Schedule_But_The_Job_Leaves_A_Closed_Period_Alone()
    {
        await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");
        await WithUnitOfWorkAsync(() => _summaries.InsertAsync(new EmployeePeriodSummary(Guid.NewGuid(), null, dec.Id, AttendanceTestData.EmployeeBId)));
        await WithUnitOfWorkAsync(async () => await _periods.SummarizeAsync(await _periodRepo.GetAsync(dec.Id)));
        (await WithUnitOfWorkAsync(() => _summaries.GetListByPeriodAsync(dec.Id))).Select(x => x.EmployeeId).ShouldBe(new[] { Emp });

        await WithUnitOfWorkAsync(async () => await _periods.CloseAsync(await _periodRepo.GetAsync(dec.Id), null));
        // 没有排班的汇总行只要汇总跑起来就会被清掉，用它证明封账周期确实没被重新汇总
        await WithUnitOfWorkAsync(() => _summaries.InsertAsync(new EmployeePeriodSummary(Guid.NewGuid(), null, dec.Id, AttendanceTestData.EmployeeBId)));

        await GetRequiredService<SummarizePeriodJob>().ExecuteAsync(new SummarizePeriodArgs(null, dec.Code));

        (await WithUnitOfWorkAsync(() => _summaries.GetListByPeriodAsync(dec.Id))).Select(x => x.EmployeeId).ShouldContain(AttendanceTestData.EmployeeBId);
    }

    /// <summary>跑完一次整期重算。测试里的作业管理器在入队处就同步执行，而线上的作业记录随重算事务一起提交、提交之后才被取走；
    /// 这里把收尾入队的作业先捕获下来，等事务落库后再执行，保持与线上一致的先后顺序。</summary>
    private async Task<RecalculationRun> RecalculateAsync(AttendancePeriod period)
    {
        List<object> tail;
        RecalculationRun run;
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            run = await WithUnitOfWorkAsync(() => _runs.StartAsync(period.DateFrom, period.DateTo, new[] { Emp }));
            var batches = capture.Captured.OfType<RecalculateEmployeesArgs>().ToList();
            capture.Captured.Clear();
            foreach (var batch in batches) await GetRequiredService<RecalculateEmployeesJob>().ExecuteAsync(batch);
            tail = capture.Captured.ToList();
        }
        foreach (var args in tail.OfType<SummarizePeriodArgs>())
            await GetRequiredService<SummarizePeriodJob>().ExecuteAsync(args);
        return run;
    }

    [Fact]
    public async Task A_Finished_Recalculation_Leaves_The_Summary_Up_To_Date()
    {
        await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");

        await RecalculateAsync(dec);

        // 没有再调一次汇总，汇总行已经跟着重算刷新
        var row = await WithUnitOfWorkAsync(() => _summaries.FindAsync(dec.Id, Emp));
        row.ShouldNotBeNull();
        row!.Figures.ScheduledDays.ShouldBe(27);
        row.Figures.CalculatedDays.ShouldBe(27);
        row.Figures.LateMinutes.ShouldBe(20);
        (await WithUnitOfWorkAsync(() => _periodRepo.GetAsync(dec.Id))).SummarizedAtUtc.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_Recalculation_With_Failed_Days_Still_Refreshes_The_Summary()
    {
        var groupId = await SeedAsync();
        var dec = (await WithUnitOfWorkAsync(() => _periods.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");
        // 班次没了，区间内每天都算失败
        await WithUnitOfWorkAsync(async () => await _shifts.DeleteAsync((await _groups.GetAsync(groupId)).WorkPattern.ShiftId!.Value));

        var run = await RecalculateAsync(dec);

        (await WithUnitOfWorkAsync(() => _runRepo.GetAsync(run.Id))).Status.ShouldBe(RecalculationRunStatus.CompletedWithErrors);
        var row = await WithUnitOfWorkAsync(() => _summaries.FindAsync(dec.Id, Emp));
        row.ShouldNotBeNull();
        row!.Figures.ScheduledDays.ShouldBe(27);
        row.Figures.CalculatedDays.ShouldBe(0);
    }
}

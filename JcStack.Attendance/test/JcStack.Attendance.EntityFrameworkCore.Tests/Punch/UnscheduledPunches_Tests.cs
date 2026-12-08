using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using MiniExcelLibs;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Punch;

/// <summary>A 在研发中心/平台组，B 在研发中心；2025-12-05 周五、12-06 周六。UTC = 本地 − 8h（Asia/Shanghai）。</summary>
public class UnscheduledPunches_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly Fri = new(2025, 12, 5);
    private static readonly DateOnly Sat = new(2025, 12, 6);
    private static readonly Guid A = AttendanceTestData.EmployeeAId;
    private static readonly Guid B = AttendanceTestData.EmployeeBId;

    private readonly IPunchRecordAppService _service;
    public UnscheduledPunches_Tests() => _service = GetRequiredService<IPunchRecordAppService>();

    private static DateTime Utc(DateOnly date, double localHours) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(localHours - 8);

    private async Task<(Guid GroupId, Guid ShiftId)> CreateGroupAsync(string name)
    {
        var shift = await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = "S-" + Guid.NewGuid().ToString("N")[..6], Name = "早班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } },
            LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await GetRequiredService<IAttendanceGroupAppService>().CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-" + Guid.NewGuid().ToString("N")[..6], Name = name,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Saturday, DayOfWeek.Sunday } },
            OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
        });
        return (group.Id, shift.Id);
    }

    /// <summary>窗口用本地小时数给出，可超过 24 表示次日。</summary>
    private Task ScheduleAsync(Guid employeeId, DateOnly date, DayKind kind, Guid groupId, Guid? shiftId = null, double windowStart = 4, double windowEnd = 28)
        => WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeDayScheduleRepository>().InsertAsync(new EmployeeDaySchedule(Guid.NewGuid(), null, employeeId, date,
            new ScheduleDecision(kind, groupId, shiftId, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, Utc(date, windowStart), Utc(date, windowEnd)))));

    private async Task<List<PunchRecord>> PunchAsync(Guid employeeId, DateOnly date, params double[] localHours)
    {
        var records = localHours.Select(h => new PunchRecord(Guid.NewGuid(), null, employeeId, Utc(date, h), PunchSource.WeCom, PunchKind.Normal, $"{employeeId:N}|{date}|{h}", null, null)).ToList();
        await WithUnitOfWorkAsync(() => GetRequiredService<IPunchRecordRepository>().InsertManyAsync(records));
        return records;
    }

    /// <summary>企微带上 / 下班方向的卡。</summary>
    private Task PunchWithSideAsync(Guid employeeId, DateOnly date, double localHour, PunchType side)
        => WithUnitOfWorkAsync(() => GetRequiredService<IPunchRecordRepository>().InsertAsync(
            new PunchRecord(Guid.NewGuid(), null, employeeId, Utc(date, localHour), PunchSource.WeCom, PunchKind.Normal, $"{employeeId:N}|{date}|{localHour}", null, null)
                .SetWeComMarks(side, WeComPunchMark.None)));

    private Task<Volo.Abp.Application.Dtos.ListResultDto<UnscheduledPunchDayDto>> ListAsync(Guid? departmentId = null, params DateOnly[] dates)
        => _service.GetUnscheduledListAsync(new GetUnscheduledPunchesInput { Dates = dates.ToList(), DepartmentId = departmentId });

    [Fact]
    public async Task Lists_Rest_Day_And_No_Schedule_Punchers_With_Their_Local_Times()
    {
        var (group, _) = await CreateGroupAsync("白班组");
        await ScheduleAsync(A, Sat, DayKind.RestDay, group);
        await PunchAsync(A, Sat, 15, 10);
        await PunchAsync(B, Sat, 11);

        var items = (await ListAsync(null, Sat)).Items;

        var a = items.Single(x => x.EmployeeId == A);
        a.ScheduleKind.ShouldBe(DayKind.RestDay);
        a.AttendanceGroupName.ShouldBe("白班组");
        a.Departments.ShouldBe("研发中心/平台组");
        a.WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);
        a.PunchCount.ShouldBe(2);
        a.PunchTimesLocal.ShouldBe(new[] { Sat.ToDateTime(new TimeOnly(10, 0)), Sat.ToDateTime(new TimeOnly(15, 0)) });
        (a.FirstPunchLocal, a.LastPunchLocal).ShouldBe((Sat.ToDateTime(new TimeOnly(10, 0)), Sat.ToDateTime(new TimeOnly(15, 0))));
        var b = items.Single(x => x.EmployeeId == B);
        b.ScheduleKind.ShouldBeNull();
        b.AttendanceGroupName.ShouldBeNull();
        // 同一天按部门排：研发中心 在 研发中心/平台组 前
        items.Select(x => x.EmployeeId).ShouldBe(new[] { B, A });

        // 部门筛选含下级部门
        (await ListAsync(AttendanceTestData.DepartmentRootId, Sat)).Items.Select(x => x.EmployeeId).ShouldBe(new[] { A, B }, ignoreOrder: true);
        (await ListAsync(AttendanceTestData.DepartmentChildId, Sat)).Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(A);
    }

    [Fact]
    public async Task Punches_In_A_Workday_Window_Including_The_Previous_Nights_Do_Not_Count()
    {
        var (group, shift) = await CreateGroupAsync("夜班组");
        // A 周五夜班窗口到周六 08:00；周六休息，06:00 是夜班下班卡，14:00 才是没排上班的卡
        await ScheduleAsync(A, Fri, DayKind.ScheduledWorkday, group, shift, windowStart: 18, windowEnd: 32);
        await ScheduleAsync(A, Sat, DayKind.RestDay, group);
        await PunchAsync(A, Sat, 6, 14);
        // B 周六上班：窗口内 09:00 与窗口外 23:30 都不列，人排了班
        await ScheduleAsync(B, Sat, DayKind.ScheduledWorkday, group, shift, windowStart: 5, windowEnd: 23);
        await PunchAsync(B, Sat, 9, 23.5);

        var item = (await ListAsync(null, Sat)).Items.ShouldHaveSingleItem();

        item.EmployeeId.ShouldBe(A);
        item.PunchTimesLocal.ShouldBe(new[] { Sat.ToDateTime(new TimeOnly(14, 0)) });
    }

    [Fact]
    public async Task Voided_Punches_Are_Ignored()
    {
        var punches = await PunchAsync(A, Sat, 10, 12);
        var voided = punches[1];
        await WithUnitOfWorkAsync(() => GetRequiredService<ICorrectionRepository>().InsertAsync(
            new AttendanceCorrection(Guid.NewGuid(), null, A, Sat, Sat, new VoidPunchPayload(voided.Id, voided.ExternalRecordId, voided.PunchTimeUtc), "重复打卡作废"), autoSave: true));

        var item = (await ListAsync(null, Sat)).Items.ShouldHaveSingleItem();

        item.PunchCount.ShouldBe(1);
        item.LastPunchLocal.ShouldBe(Sat.ToDateTime(new TimeOnly(10, 0)));
    }

    [Fact]
    public async Task Night_Shift_Tail_On_A_Rest_Day_Is_Not_Reported()
    {
        var (group, shift) = await CreateGroupAsync("白班组");
        await ScheduleAsync(A, Fri, DayKind.ScheduledWorkday, group, shift, windowStart: 5, windowEnd: 23);
        await ScheduleAsync(A, Sat, DayKind.RestDay, group);
        // 周五晚上才上、周六早上下：一对卡归周五，周六这张下班卡是尾卡
        await PunchWithSideAsync(A, Fri, 19.7, PunchType.CheckIn);
        await PunchWithSideAsync(A, Sat, 8.1, PunchType.CheckOut);

        (await ListAsync(null, Sat)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Rest_Day_Night_Shift_On_The_Last_Queried_Day_Lists_Its_Whole_Night_But_Not_The_Previous_Tail()
    {
        // 周六休息，晚上来上夜班到周日早上；周日排的夜班窗口 18:00 才开始，零点后的卡只能列在周六。周五晚班的周六尾卡不算周六的
        var (group, shift) = await CreateGroupAsync("夜班组");
        var sun = Sat.AddDays(1);
        await ScheduleAsync(A, Fri, DayKind.ScheduledWorkday, group, shift, windowStart: 5, windowEnd: 23);
        await ScheduleAsync(A, Sat, DayKind.RestDay, group, windowStart: 0, windowEnd: 24);
        await ScheduleAsync(A, sun, DayKind.ScheduledWorkday, group, shift, windowStart: 18, windowEnd: 32);
        await PunchWithSideAsync(A, Fri, 19.7, PunchType.CheckIn);
        await PunchWithSideAsync(A, Sat, 8.1, PunchType.CheckOut);
        await PunchWithSideAsync(A, Sat, 19.75, PunchType.CheckIn);
        await PunchWithSideAsync(A, sun, 2, PunchType.CheckOut);
        await PunchWithSideAsync(A, sun, 3, PunchType.CheckIn);
        await PunchWithSideAsync(A, sun, 8, PunchType.CheckOut);

        var item = (await ListAsync(null, Sat)).Items.ShouldHaveSingleItem();

        item.PunchTimesLocal.ShouldBe(new[] { Sat.ToDateTime(new TimeOnly(19, 45)), sun.ToDateTime(new TimeOnly(2, 0)), sun.ToDateTime(new TimeOnly(3, 0)), sun.ToDateTime(new TimeOnly(8, 0)) });
    }

    [Fact]
    public async Task Night_Shift_Tail_Is_Not_Reported_When_The_Evening_Check_In_Is_A_Makeup()
    {
        var (group, shift) = await CreateGroupAsync("白班组");
        await ScheduleAsync(A, Fri, DayKind.ScheduledWorkday, group, shift, windowStart: 5, windowEnd: 23);
        await ScheduleAsync(A, Sat, DayKind.RestDay, group);
        // 周五晚上的上班卡是补卡生成的，没有企微方向，方向只在补卡单上
        var makeupPunch = new PunchRecord(Guid.NewGuid(), null, A, Utc(Fri, 19 + 40 / 60.0), PunchSource.Makeup, PunchKind.Normal, "makeup|" + Guid.NewGuid().ToString("N"), null, null);
        await WithUnitOfWorkAsync(() => GetRequiredService<IPunchRecordRepository>().InsertAsync(makeupPunch));
        var request = new MakeupRequest(Guid.NewGuid(), null, A, Guid.NewGuid().ToString("N"), null)
            .SetDetails(Fri, PunchType.CheckIn, null, makeupPunch.PunchTimeUtc).LinkPunch(makeupPunch.Id);
        request.SetStatus(ImportedRequestStatus.Approved);
        await WithUnitOfWorkAsync(() => GetRequiredService<IMakeupRequestRepository>().InsertAsync(request));
        await PunchWithSideAsync(A, Sat, 8 + 7 / 60.0, PunchType.CheckOut);

        (await ListAsync(null, Sat)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Another_Employees_Unapproved_Makeup_At_The_Same_Minute_Does_Not_Drop_This_Employees_Punch()
    {
        var (group, shift) = await CreateGroupAsync("白班组");
        await ScheduleAsync(A, Fri, DayKind.ScheduledWorkday, group, shift, windowStart: 5, windowEnd: 23);
        await ScheduleAsync(A, Sat, DayKind.RestDay, group);
        await PunchWithSideAsync(A, Fri, 19 + 40 / 60.0, PunchType.CheckIn);
        await PunchWithSideAsync(A, Sat, 8 + 7 / 60.0, PunchType.CheckOut);
        // B 周五 19:40 有一张被驳回的补卡（企微明细里没撤掉的那张卡也在）
        await PunchWithSideAsync(B, Fri, 19 + 40 / 60.0, PunchType.CheckIn);
        var rejected = new MakeupRequest(Guid.NewGuid(), null, B, Guid.NewGuid().ToString("N"), null)
            .SetDetails(Fri, PunchType.CheckIn, null, Utc(Fri, 19 + 40 / 60.0));
        rejected.SetStatus(ImportedRequestStatus.Rejected);
        await WithUnitOfWorkAsync(() => GetRequiredService<IMakeupRequestRepository>().InsertAsync(rejected));

        (await ListAsync(null, Sat)).Items.ShouldBeEmpty();
    }
}

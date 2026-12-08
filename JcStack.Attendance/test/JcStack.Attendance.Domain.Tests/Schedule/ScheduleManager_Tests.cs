using JcStack.Attendance.Timing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using NSubstitute;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ScheduleManager_Tests
{
    private static readonly Guid HealthyGroupId = Guid.NewGuid();
    private static readonly DateOnly RestDay = ScheduleManagerFixture.RestDay;

    [Fact]
    public async Task Generate_Skips_The_Broken_Employee_Day_And_Still_Writes_The_Rest_Of_The_Batch()
    {
        // 批量生成常常几百人一批；一条被写坏的基准日不该让排在后面的所有人都拿不到排班
        var (manager, brokenEmployeeId, healthyEmployeeId, from, to, scheduleRepository) = BuildManagerWithCorruptedAndHealthyEmployees();

        var result = await manager.GenerateAsync(new[] { brokenEmployeeId, healthyEmployeeId }, from, to);

        var days = to.DayNumber - from.DayNumber + 1;
        result.DaysSkipped.ShouldBe(days);
        (await scheduleRepository.GetListByEmployeesAsync(new[] { healthyEmployeeId }, from, to)).Count.ShouldBe(days);
        (await scheduleRepository.GetListByEmployeesAsync(new[] { brokenEmployeeId }, from, to)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Days_Outside_Employment_Follow_The_Group_Of_The_Nearest_Employed_Day()
    {
        // 5 月 18 日入职、5 月 22 日离职，双休组：入职前 5/1–5/17 有 11 个工作日，离职后 5/23–5/31 有 5 个；整月在职的人不返回
        var partial = ScheduleManagerFixture.NewEmployee(Guid.NewGuid()).CorrectHireDate(new DateOnly(2026, 5, 18)).Terminate(new DateOnly(2026, 5, 22));
        var whole = ScheduleManagerFixture.NewEmployee(Guid.NewGuid());
        var fixture = ScheduleManagerFixture.Build(
            new[] { partial, whole },
            new[] { ScheduleManagerFixture.NewWeeklyGroup(HealthyGroupId, "HG", "健康组") },
            new[] { new EmployeeAssignment(Guid.NewGuid(), null, partial.Id, HealthyGroupId, new DateOnly(2026, 5, 18), new DateOnly(2026, 5, 22), AssignmentSource.Roster, null),
                ScheduleManagerFixture.NewAssignment(whole.Id, HealthyGroupId) });

        var kinds = await fixture.Manager.ResolveKindsOutsideEmploymentAsync(new[] { partial.Id, whole.Id }, new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31));

        kinds.Keys.ShouldBe(new[] { partial.Id });
        kinds[partial.Id].Count.ShouldBe(26);
        kinds[partial.Id].Count(k => k.Kind == DayKind.ScheduledWorkday).ShouldBe(16);
    }

    [Fact]
    public async Task Group_pattern_day_kinds_follow_the_rule_version_of_that_day()
    {
        // 组从 6 月 1 日起改成单休（只休周日）：5/30（周六）仍按当时的双休算休息日，6/6（周六）按新规则是工作日
        var employee = ScheduleManagerFixture.NewEmployee(Guid.NewGuid());
        var group = ScheduleManagerFixture.NewWeeklyGroup(HealthyGroupId, "HG", "健康组");
        var rules = group.CurrentRules();
        group.ReplaceTimeline(new List<(DateOnly?, AttendanceGroupRules)>
        {
            (null, rules),
            (new DateOnly(2026, 6, 1), rules with { WorkPattern = WorkPattern.Weekly(ScheduleManagerFixture.DayShiftId, new[] { DayOfWeek.Sunday }) }),
        });
        var fixture = ScheduleManagerFixture.Build(new[] { employee }, new[] { group }, new[] { ScheduleManagerFixture.NewAssignment(employee.Id, HealthyGroupId) });
        DateOnly oldSaturday = new(2026, 5, 30), newSaturday = new(2026, 6, 6);

        var kinds = await fixture.Manager.ResolveGroupPatternKindsAsync(new Dictionary<Guid, IReadOnlyCollection<DateOnly>> { [employee.Id] = new[] { oldSaturday, newSaturday } });

        kinds[employee.Id][oldSaturday].ShouldBe(DayKind.RestDay);
        kinds[employee.Id][newSaturday].ShouldBe(DayKind.ScheduledWorkday);
    }

    [Fact]
    public async Task Probe_Stops_When_The_Token_Is_Cancelled_Mid_Loop()
    {
        // 第一个员工正常解析完；token 在第二个员工被取到之前才取消——用来钉住循环体内的检查点，
        // 而不是被入口处某个仓储调用天然抛出的 OperationCanceledException 蒙混过关
        var employeeIds = new List<Guid> { Guid.NewGuid(), Guid.NewGuid() };
        var employees = employeeIds.Select(ScheduleManagerFixture.NewEmployee).ToList();
        var fixture = ScheduleManagerFixture.Build(
            employees,
            new[] { ScheduleManagerFixture.NewWeeklyGroup(HealthyGroupId, "HG", "健康组") },
            employeeIds.Select(id => ScheduleManagerFixture.NewAssignment(id, HealthyGroupId)).ToList());

        using var cts = new CancellationTokenSource();
        fixture.Employees.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(_ => { cts.Cancel(); return employees; });

        await Should.ThrowAsync<OperationCanceledException>(() => fixture.Manager.ProbeConfigurationAsync(employeeIds, RestDay.AddDays(-2), RestDay.AddDays(2), cts.Token));
    }

    [Fact]
    public async Task Generate_preloads_shifts_of_all_versions()
    {
        // 11-01 起组换了班次和日历；补排 10 月时用的是旧版本，只有旧版本引用的班次与日历也得载入
        var employeeId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var oldShift = Shift.CreateFixed(Guid.NewGuid(), null, "OLD", "旧班", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17)) }, 0, 0);
        var newShift = Shift.CreateFixed(Guid.NewGuid(), null, "NEW", "新班", new[] { new CheckInSegment(0, TimeSpan.FromHours(9), TimeSpan.FromHours(18)) }, 0, 0);
        var weekend = new[] { DayOfWeek.Saturday, DayOfWeek.Sunday };
        var group = new AttendanceGroup(groupId, null, "AG-V", "组", WorkPattern.Weekly(oldShift.Id, weekend), ScheduleManagerFixture.StandardOvertimeRules());
        group.SetHolidayCalendarCode("OLD-CAL");
        var oldRules = group.CurrentRules();
        group.ReplaceTimeline(new List<(DateOnly?, AttendanceGroupRules)>
        {
            (null, oldRules),
            (new DateOnly(2026, 11, 1), oldRules with { WorkPattern = WorkPattern.Weekly(newShift.Id, weekend), HolidayCalendarCode = null })
        });
        var holiday = new DateOnly(2026, 10, 27);
        var calendar = new HolidayCalendar(Guid.NewGuid(), null, "OLD-CAL", 2026, "旧日历");
        calendar.ReplaceEntries(new[] { (holiday, HolidayEntryType.Company, (string?)null, HolidayEntrySource.Manual) });
        var schedules = NewRecordingScheduleRepository();
        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) }, new[] { group },
            new[] { ScheduleManagerFixture.NewAssignment(employeeId, groupId) },
            schedules: schedules, shiftCatalog: new[] { oldShift, newShift }, calendarCatalog: new[] { calendar });
        var from = new DateOnly(2026, 10, 26);
        var to = new DateOnly(2026, 10, 30);

        var result = await fixture.Manager.GenerateAsync(new[] { employeeId }, from, to);

        result.DaysSkipped.ShouldBe(0);
        var rows = await schedules.GetListByEmployeesAsync(new[] { employeeId }, from, to);
        rows.Single(r => r.Date == holiday).Kind.ShouldBe(DayKind.CompanyHoliday);
        rows.Where(r => r.Date != holiday).Select(r => r.ShiftId).ShouldAllBe(id => id == oldShift.Id);
    }

    private static (ScheduleManager Manager, Guid BrokenEmployeeId, Guid HealthyEmployeeId, DateOnly From, DateOnly To, IEmployeeDayScheduleRepository Schedules)
        BuildManagerWithCorruptedAndHealthyEmployees()
    {
        var brokenEmployeeId = Guid.NewGuid();
        var healthyEmployeeId = Guid.NewGuid();
        var brokenGroupId = Guid.NewGuid();

        var brokenPattern = WorkPattern.Cycle(new Guid?[] { ScheduleManagerFixture.DayShiftId, null }, new DateOnly(2026, 4, 27));
        ScheduleManagerFixture.CorruptAnchorDate(brokenPattern);
        var brokenGroup = new AttendanceGroup(brokenGroupId, null, "BG", "基准日损坏组", brokenPattern, ScheduleManagerFixture.StandardOvertimeRules());
        var healthyGroup = ScheduleManagerFixture.NewWeeklyGroup(HealthyGroupId, "HG", "健康组");

        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(brokenEmployeeId), ScheduleManagerFixture.NewEmployee(healthyEmployeeId) },
            new[] { brokenGroup, healthyGroup },
            new[] { ScheduleManagerFixture.NewAssignment(brokenEmployeeId, brokenGroupId), ScheduleManagerFixture.NewAssignment(healthyEmployeeId, HealthyGroupId) },
            schedules: NewRecordingScheduleRepository());

        return (fixture.Manager, brokenEmployeeId, healthyEmployeeId, RestDay.AddDays(-2), RestDay.AddDays(2), fixture.Schedules);
    }

    /// <summary>把写入的排班行记在内存里再按查询条件回放，用例才能断言「谁拿到了排班、谁没有」。</summary>
    private static IEmployeeDayScheduleRepository NewRecordingScheduleRepository()
    {
        var rows = new List<EmployeeDaySchedule>();
        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        schedules.GetListByEmployeesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var ids = (IReadOnlyCollection<Guid>)ci[0];
                var rangeFrom = (DateOnly)ci[1];
                var rangeTo = (DateOnly)ci[2];
                return rows.Where(r => ids.Contains(r.EmployeeId) && r.Date >= rangeFrom && r.Date <= rangeTo).ToList();
            });
        schedules.InsertAsync(Arg.Any<EmployeeDaySchedule>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var row = (EmployeeDaySchedule)ci[0];
                rows.Add(row);
                return row;
            });
        // 回放的是同一批实体实例，UpdateAsync 的改动已经落在对象上，只有删除要从表里摘掉
        schedules.DeleteAsync(Arg.Do<EmployeeDaySchedule>(row => rows.Remove(row)), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        return schedules;
    }

    [Fact]
    public async Task Generate_Clips_The_Previous_Day_Left_Outside_The_Range_Against_The_Day_Being_Regenerated()
    {
        // 分段重排是常态：组配置从今天起重排、分配从生效日起重排。前一日的夜班窗口伸进首日凌晨，
        // 首日又被改成休息日（自然日窗口从 00:00 起），两行会同时覆盖凌晨那段，同一张打卡被两天各取一次
        var employeeId = Guid.NewGuid();
        var schedules = NewRecordingScheduleRepository();
        var nightOverride = NewNightOverride(employeeId);
        await BuildFixtureForClipping(employeeId, schedules, new[] { nightOverride }).Manager.GenerateAsync(new[] { employeeId }, NightDay, NextDay);

        var rows = await schedules.GetListByEmployeesAsync(new[] { employeeId }, NightDay, NextDay);
        var nightRow = rows.Single(r => r.Date == NightDay);
        var nextRow = rows.Single(r => r.Date == NextDay);
        nightRow.WindowEndUtc.ShouldBe(nextRow.WindowStartUtc);
        var versionBefore = nightRow.Version;

        var toRestDay = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, employeeId, NextDay, ScheduleOverrideKind.RestDay, null, null);
        await BuildFixtureForClipping(employeeId, schedules, new[] { nightOverride, toRestDay }).Manager.GenerateAsync(new[] { employeeId }, NextDay, NextDay);

        nightRow.WindowEndUtc.ShouldBeLessThanOrEqualTo(nextRow.WindowStartUtc);
        nightRow.Version.ShouldBeGreaterThan(versionBefore);
    }

    [Fact]
    public async Task Night_Shift_Followed_By_A_Day_Shift_Keeps_Its_Last_CheckOut_Minute()
    {
        // 白班窗口从凌晨就开始，按「后一日窗口开始」截断会把夜班 08:00 的下班卡划给白班；分界要退到夜班末段结束后一分钟
        var employeeId = Guid.NewGuid();
        var schedules = NewRecordingScheduleRepository();
        await BuildFixtureForClipping(employeeId, schedules, new[] { NewNightOverride(employeeId) }).Manager.GenerateAsync(new[] { employeeId }, NightDay, NextDay);

        var rows = await schedules.GetListByEmployeesAsync(new[] { employeeId }, NightDay, NextDay);
        var boundary = LocalTime.ToUtc(NextDay, new TimeSpan(8, 1, 0), ScheduleManagerFixture.Tz);
        rows.Single(r => r.Date == NightDay).WindowEndUtc.ShouldBe(boundary);
        rows.Single(r => r.Date == NextDay).WindowStartUtc.ShouldBe(boundary);
    }

    [Fact]
    public async Task Generate_Clips_The_Regenerated_Day_Against_The_Next_Day_Left_Outside_The_Range()
    {
        // 反向：只重排夜班那天，它的窗口会重新解析成未截断的样子，必须再按次日既有行截回去
        var employeeId = Guid.NewGuid();
        var schedules = NewRecordingScheduleRepository();
        var overrides = new[] { NewNightOverride(employeeId) };
        var fixture = BuildFixtureForClipping(employeeId, schedules, overrides);
        await fixture.Manager.GenerateAsync(new[] { employeeId }, NightDay, NextDay);

        await fixture.Manager.GenerateAsync(new[] { employeeId }, NightDay, NightDay);

        var rows = await schedules.GetListByEmployeesAsync(new[] { employeeId }, NightDay, NextDay);
        rows.Single(r => r.Date == NightDay).WindowEndUtc.ShouldBeLessThanOrEqualTo(rows.Single(r => r.Date == NextDay).WindowStartUtc);
    }

    /// <summary>夜班（末段到次日 05:30）接按打卡定的白班：与夜班上班卡配成一对的下班卡留在夜班那天，分界推到它之后一分钟；
    /// 没配上对的下班卡、夜班窗口外的卡不推，没开按打卡匹配时仍是末段结束后一分钟。时刻相对夜班那天零点。</summary>
    [Theory]
    [InlineData("1.05:45", null, true, null, "1.05:46")]
    [InlineData("1.05:28", null, true, null, "1.05:31")]
    [InlineData("1.05:28", "1.06:30", true, null, "1.05:31")]
    [InlineData("1.05:45", null, true, "1.05:40", "1.05:31")]
    [InlineData("1.05:45", null, false, null, "1.05:31")]
    public async Task Night_Shift_Keeps_Its_Late_Trailing_CheckOut_Before_The_Next_Day_Shift(string trailingCheckOut, string? strayCheckOut, bool matchByPunch, string? nightWindowEnd, string boundary)
    {
        var employeeId = Guid.NewGuid();
        var night = Shift.CreateFixed(NightShiftId, null, "NIGHT", "晚班",
            new[] { new CheckInSegment(0, TimeSpan.FromHours(20), TimeSpan.FromHours(24)), new CheckInSegment(1, TimeSpan.FromHours(25.5), TimeSpan.FromHours(29.5)) }, 0, 0);
        if (nightWindowEnd != null) night.SetPunchWindow(TimeSpan.FromHours(18), TimeSpan.Parse(nightWindowEnd));
        var group = ScheduleManagerFixture.NewWeeklyGroup(HealthyGroupId, "HG", "一线");
        if (matchByPunch)
            group.SetShiftMatch(ShiftMatch.Create(new[]
            {
                new ShiftMatchCandidate(ScheduleManagerFixture.DayShiftId, new TimeSpan(4, 30, 0), TimeSpan.FromHours(18)),
                new ShiftMatchCandidate(NightShiftId, TimeSpan.FromHours(18), new TimeSpan(28, 30, 0))
            }));
        var times = new List<(string At, PunchType Side)> { ("19:55", PunchType.CheckIn), ("1.00:02", PunchType.CheckOut), ("1.01:28", PunchType.CheckIn), (trailingCheckOut, PunchType.CheckOut) };
        if (strayCheckOut != null) times.Add((strayCheckOut, PunchType.CheckOut));
        times.Add(("1.07:50", PunchType.CheckIn));
        times.Add(("1.17:35", PunchType.CheckOut));
        var punches = times.Select(t =>
            new PunchRecord(Guid.NewGuid(), null, employeeId, LocalTime.ToUtc(NightDay, TimeSpan.Parse(t.At), ScheduleManagerFixture.Tz), PunchSource.WeCom, PunchKind.Normal, t.At, null, null)
                .SetWeComMarks(t.Side, WeComPunchMark.None)).ToList();
        var evidence = MatchEvidence.From(punches, new Dictionary<Guid, PunchType>(), _ => false,
            Array.Empty<LeaveRequest>(), Array.Empty<OutingRequest>(), Array.Empty<BusinessTripRequest>(), ScheduleManagerFixture.Tz);
        var schedules = NewRecordingScheduleRepository();
        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) }, new[] { group }, new[] { ScheduleManagerFixture.NewAssignment(employeeId, HealthyGroupId) },
            overrides: matchByPunch ? null : new[] { NewNightOverride(employeeId) }, schedules: schedules,
            shiftCatalog: new[] { ScheduleManagerFixture.NewDayShift(), night }, matchEvidence: new Dictionary<Guid, MatchEvidence> { [employeeId] = evidence });

        await fixture.Manager.GenerateAsync(new[] { employeeId }, NightDay, NextDay);

        var rows = await schedules.GetListByEmployeesAsync(new[] { employeeId }, NightDay, NextDay);
        rows.Single(r => r.Date == NightDay).ShiftId.ShouldBe(NightShiftId);
        rows.Single(r => r.Date == NextDay).ShiftId.ShouldBe(ScheduleManagerFixture.DayShiftId);
        var expected = LocalTime.ToUtc(NightDay, TimeSpan.Parse(boundary), ScheduleManagerFixture.Tz);
        rows.Single(r => r.Date == NightDay).WindowEndUtc.ShouldBe(expected);
        rows.Single(r => r.Date == NextDay).WindowStartUtc.ShouldBe(expected);
    }

    // 周一上夜班（20:00 至次日 08:00），周二白班：夜班窗口必然伸进周二凌晨
    private static readonly DateOnly NightDay = new(2026, 1, 5);
    private static readonly DateOnly NextDay = new(2026, 1, 6);
    private static readonly Guid NightShiftId = Guid.NewGuid();

    private static ScheduleOverride NewNightOverride(Guid employeeId)
        => new(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, employeeId, NightDay, ScheduleOverrideKind.ScheduledWorkday, NightShiftId, null);

    private static ScheduleManagerFixture.Fixture BuildFixtureForClipping(
        Guid employeeId, IEmployeeDayScheduleRepository schedules, IReadOnlyList<ScheduleOverride> overrides)
    {
        var night = Shift.CreateFixed(NightShiftId, null, "NIGHT", "夜班",
            new[] { new CheckInSegment(0, TimeSpan.FromHours(20), TimeSpan.FromHours(24)), new CheckInSegment(1, TimeSpan.FromHours(28), TimeSpan.FromHours(32)) },
            0, 0);
        return ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) },
            new[] { ScheduleManagerFixture.NewWeeklyGroup(HealthyGroupId, "HG", "健康组") },
            new[] { ScheduleManagerFixture.NewAssignment(employeeId, HealthyGroupId) },
            overrides: overrides,
            schedules: schedules,
            shiftCatalog: new[] { ScheduleManagerFixture.NewDayShift(), night });
    }
}

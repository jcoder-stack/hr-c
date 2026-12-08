using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using NSubstitute;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ScheduleConfigurationProbe_Tests
{
    private static readonly Guid ActiveGroupId = Guid.NewGuid();
    private static readonly DateOnly RestDay = ScheduleManagerFixture.RestDay;
    // 周五，周模式下的工作日
    private static readonly DateOnly Workday = ScheduleManagerFixture.RestDay.AddDays(-1);

    [Fact]
    public async Task Probe_Reports_The_Day_And_Code_When_An_Override_Needs_A_Shift_But_Has_None_And_Writes_Nothing()
    {
        // 休息日被覆盖为工作日却没指定班次：生成器逐日解析时会抛，那一天就是配置错
        var (manager, employeeId, blockedDay, schedules) = BuildManagerWithBlockedDay();

        var issues = await manager.ProbeConfigurationAsync(new[] { employeeId }, blockedDay.AddDays(-2), blockedDay.AddDays(2));

        var issue = issues.ShouldHaveSingleItem();
        issue.EmployeeId.ShouldBe(employeeId);
        issue.Date.ShouldBe(blockedDay);
        issue.ErrorCode.ShouldBe(AttendanceErrorCodes.ScheduleOverrideShiftRequired);

        // 探针是只读的：巡检会在工作台这种热路径上调它，绝不能顺手改库
        await schedules.DidNotReceive().InsertAsync(Arg.Any<EmployeeDaySchedule>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await schedules.DidNotReceive().UpdateAsync(Arg.Any<EmployeeDaySchedule>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await schedules.DidNotReceive().DeleteAsync(Arg.Any<EmployeeDaySchedule>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Probe_Carries_The_Exception_Data_As_Detail_But_Excludes_Date_And_EmployeeId()
    {
        // WithData 挂的是根因定位信息（如被删的班次 Id）；员工与日期已经在行上，混进 Detail 会让同一根因逐日唯一、永远折不起来
        var employeeId = Guid.NewGuid();
        var missingShiftId = Guid.NewGuid();
        var overrideWithMissingShift = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, employeeId, RestDay,
            ScheduleOverrideKind.ScheduledWorkday, missingShiftId, null);
        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) },
            new[] { NewActiveGroup() },
            new[] { ScheduleManagerFixture.NewAssignment(employeeId, ActiveGroupId) },
            overrides: new[] { overrideWithMissingShift });

        var issues = await fixture.Manager.ProbeConfigurationAsync(new[] { employeeId }, RestDay.AddDays(-2), RestDay.AddDays(2));

        var issue = issues.ShouldHaveSingleItem();
        issue.ErrorCode.ShouldBe(AttendanceErrorCodes.ShiftNotFound);
        issue.Detail.ShouldNotBeNullOrEmpty();
        issue.Detail.ShouldContain($"ShiftId={missingShiftId}");
        issue.Detail.ShouldNotContain("EmployeeId=");
        issue.Detail.ShouldNotContain("Date=");
    }

    [Fact]
    public async Task Probe_Reports_The_Same_Code_And_Detail_For_Two_Days_Blocked_By_The_Same_Group_Override_So_They_Can_Fold()
    {
        // 组级覆盖漏配班次，会在管辖到的每个工作日同质地报错；折叠靠（错误码, Detail）配对，
        // 两者都不能掺进逐日才唯一的 Date/EmployeeId，否则同一根因永远折不到一行
        var employeeId = Guid.NewGuid();
        // 两个都是周模式下的休息日（周六），组级覆盖把它们改成工作日却不指定班次，各自独立触发同一个错误码
        var firstRestDay = RestDay;
        var secondRestDay = RestDay.AddDays(7);
        var groupOverrides = new[]
        {
            new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.AttendanceGroup, ActiveGroupId, firstRestDay, ScheduleOverrideKind.ScheduledWorkday, null, null),
            new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.AttendanceGroup, ActiveGroupId, secondRestDay, ScheduleOverrideKind.ScheduledWorkday, null, null),
        };
        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) },
            new[] { NewActiveGroup() },
            new[] { ScheduleManagerFixture.NewAssignment(employeeId, ActiveGroupId) },
            overrides: groupOverrides);

        var issues = await fixture.Manager.ProbeConfigurationAsync(new[] { employeeId }, firstRestDay, secondRestDay);

        var firstIssue = issues.Single(i => i.Date == firstRestDay);
        var secondIssue = issues.Single(i => i.Date == secondRestDay);
        firstIssue.ErrorCode.ShouldBe(secondIssue.ErrorCode);
        firstIssue.Detail.ShouldBe(secondIssue.Detail);
    }

    [Fact]
    public async Task Probe_Is_Silent_When_Every_Day_Resolves_And_Existing_Rows_Match()
    {
        var employeeId = Guid.NewGuid();
        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) },
            new[] { NewActiveGroup() },
            new[] { ScheduleManagerFixture.NewAssignment(employeeId, ActiveGroupId) });
        (await fixture.Manager.ProbeConfigurationAsync(new[] { employeeId }, RestDay.AddDays(-2), RestDay.AddDays(2))).ShouldBeEmpty();

        var (manager, generatedFor, schedules, rows) = await BuildManagerWithGeneratedRowsAsync();
        StubExistingRows(schedules, rows);
        (await manager.ProbeConfigurationAsync(new[] { generatedFor }, Workday.AddDays(-2), Workday.AddDays(2))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Probe_Continues_Past_A_Non_BusinessException_And_Tags_It_With_The_Fallback_Code()
    {
        // 循环考勤组的基准日被非领域路径写成 NULL（如 EF Core 物化时绕过工厂校验），
        // ScheduleGenerator.Resolve 会抛 NullReferenceException 而不是 BusinessException——探针不能被这类异常打断
        var (manager, corruptedEmployeeId, cleanEmployeeId, from, to) = BuildManagerWithCorruptedAnchor();

        var issues = await manager.ProbeConfigurationAsync(new[] { corruptedEmployeeId, cleanEmployeeId }, from, to);

        var corruptedIssues = issues.Where(i => i.EmployeeId == corruptedEmployeeId).ToList();
        corruptedIssues.Count.ShouldBe(to.DayNumber - from.DayNumber + 1);
        corruptedIssues.ShouldAllBe(i => i.ErrorCode == AttendanceErrorCodes.ScheduleConfigurationUnresolvable);
        // 探针没有被前一名员工的异常整批打断：排在后面的干净配置员工照常探测完，没有留下任何问题
        issues.ShouldNotContain(i => i.EmployeeId == cleanEmployeeId);
    }

    [Fact]
    public async Task Probe_Returns_The_Same_Issues_In_The_Same_Order_As_Probing_Each_Employee_Alone()
    {
        // 探针按员工并行，结果要重新排回「入参员工次序 + 日期」；顺序一旦漂移，
        // 巡检页按（错误码, Detail）折叠连续日期的那一步就会把同一根因散成好几行
        var firstEmployeeId = Guid.NewGuid();
        var cleanEmployeeId = Guid.NewGuid();
        var lastEmployeeId = Guid.NewGuid();
        var employeeIds = new[] { firstEmployeeId, cleanEmployeeId, lastEmployeeId };
        // 两个周休日被覆盖成一个已不存在的班次：头尾两名员工各错两天，中间那名干净
        var blockedDays = new[] { RestDay, RestDay.AddDays(7) };
        var missingShiftId = Guid.NewGuid();
        var blockingOverrides = new[] { firstEmployeeId, lastEmployeeId }
            .SelectMany(id => blockedDays.Select(day => new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, id, day,
                ScheduleOverrideKind.ScheduledWorkday, missingShiftId, null)))
            .ToArray();
        var fixture = ScheduleManagerFixture.Build(
            employeeIds.Select(ScheduleManagerFixture.NewEmployee).ToArray(),
            new[] { NewActiveGroup() },
            employeeIds.Select(id => ScheduleManagerFixture.NewAssignment(id, ActiveGroupId)).ToArray(),
            overrides: blockingOverrides);
        var from = RestDay.AddDays(-2);
        var to = RestDay.AddDays(7);

        var issues = await fixture.Manager.ProbeConfigurationAsync(employeeIds, from, to);

        var oneByOne = new List<ScheduleConfigurationIssue>();
        foreach (var employeeId in employeeIds)
            oneByOne.AddRange(await fixture.Manager.ProbeConfigurationAsync(new[] { employeeId }, from, to));
        oneByOne.Count.ShouldBe(4);
        issues.ShouldBe(oneByOne);
    }

    [Fact]
    public async Task Probe_Skips_A_Day_That_Falls_Inside_A_Closed_Period()
    {
        // GenerateAsync 对封账日直接跳过、不回写排班行；探针报一件封账期内做不到的事只会制造噪声
        var closedRange = new ClosedRange(RestDay, RestDay, "2026-05");
        var (manager, employeeId, blockedDay, _) = BuildManagerWithBlockedDay(new[] { closedRange });

        var issues = await manager.ProbeConfigurationAsync(new[] { employeeId }, blockedDay.AddDays(-2), blockedDay.AddDays(2));

        issues.ShouldBeEmpty();
    }

    [Fact]
    public async Task Probe_Reports_A_Stale_Row_When_The_Current_Configuration_Resolves_Differently()
    {
        // 改配置不会自动重排，旧行还在、还能解析，只是答案变了——核算会一直用旧答案，巡检必须能看见
        var (manager, employeeId, schedules, rows) = await BuildManagerWithGeneratedRowsAsync();
        var current = rows.Single(r => r.Date == Workday);
        // 在真实决定的基础上只换掉班次：比对的是「当前配置解析出来的答案」，不是手搓的假行
        var staleRow = new EmployeeDaySchedule(Guid.NewGuid(), null, employeeId, Workday,
            new ScheduleDecision(current.Kind, current.AttendanceGroupId!.Value, Guid.NewGuid(), current.AssignmentSource, current.DecidedBy,
                current.WindowStartUtc, current.WindowEndUtc));
        StubExistingRows(schedules, new[] { staleRow });

        var issues = await manager.ProbeConfigurationAsync(new[] { employeeId }, Workday, Workday);

        var issue = issues.ShouldHaveSingleItem();
        issue.EmployeeId.ShouldBe(employeeId);
        issue.Date.ShouldBe(Workday);
        issue.ErrorCode.ShouldBe(AttendanceErrorCodes.ScheduleStale);
        issue.Detail.ShouldNotBeNullOrEmpty();
        issue.Detail.ShouldContain("ShiftId");
    }

    [Fact]
    public async Task Probe_Reports_A_Row_Whose_Day_No_Longer_Resolves_To_Any_Group()
    {
        // 分配被删后该日解析不出任何组，重排会把旧行删掉；「报过期 ⇔ 重排会改」要求删除这一种也报出来
        var employeeId = Guid.NewGuid();
        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        var generated = await GenerateRowsAsync(employeeId, schedules, new[] { ScheduleManagerFixture.NewAssignment(employeeId, ActiveGroupId) });
        StubExistingRows(schedules, new[] { generated.Single(r => r.Date == Workday) });

        // 同一批行喂给一个没有任何分配、也没有默认组的管理器：解析返回 null
        var unassigned = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) },
            new[] { NewActiveGroup() },
            Array.Empty<EmployeeAssignment>(),
            schedules: schedules);

        var issues = await unassigned.Manager.ProbeConfigurationAsync(new[] { employeeId }, Workday, Workday);

        var issue = issues.ShouldHaveSingleItem();
        issue.Date.ShouldBe(Workday);
        issue.ErrorCode.ShouldBe(AttendanceErrorCodes.ScheduleStale);
        issue.Detail.ShouldBe("Changed=Removed");
    }

    [Fact]
    public async Task Probe_Stays_Silent_When_Adjacent_Windows_Were_Clipped_On_Generation()
    {
        // 生成会把相邻重叠的窗口互相截断后再落库；探针若拿未截断的解析结果比对，
        // 跨日夜班这类天天重叠的配置会永远报 Changed=Window，可重排回写的还是同一个值
        var employeeId = Guid.NewGuid();
        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        // 容差 8 小时 + 白班 9.5 小时跨度 > 24 小时，相邻两日的窗口必定重叠
        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) },
            new[] { NewActiveGroup() },
            new[] { ScheduleManagerFixture.NewAssignment(employeeId, ActiveGroupId) },
            schedules: schedules,
            toleranceHours: 8);

        StubExistingRows(schedules, Array.Empty<EmployeeDaySchedule>());
        var inserted = new List<EmployeeDaySchedule>();
        await schedules.InsertAsync(Arg.Do<EmployeeDaySchedule>(inserted.Add), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await fixture.Manager.GenerateAsync(new[] { employeeId }, Workday.AddDays(-2), Workday.AddDays(2));
        inserted.ShouldNotBeEmpty();
        StubExistingRows(schedules, inserted);

        var issues = await fixture.Manager.ProbeConfigurationAsync(new[] { employeeId }, Workday.AddDays(-2), Workday.AddDays(2));

        issues.ShouldBeEmpty();
    }

    // 既有行必须是当前配置真实生成出来的，手工拼的行只能证明比对函数被调用过，证明不了「报过期 ⇔ 重排会改」
    private static async Task<(ScheduleManager Manager, Guid EmployeeId, IEmployeeDayScheduleRepository Schedules, IReadOnlyList<EmployeeDaySchedule> Rows)>
        BuildManagerWithGeneratedRowsAsync()
    {
        var employeeId = Guid.NewGuid();
        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        var rows = await GenerateRowsAsync(employeeId, schedules, new[] { ScheduleManagerFixture.NewAssignment(employeeId, ActiveGroupId) });
        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) },
            new[] { NewActiveGroup() },
            new[] { ScheduleManagerFixture.NewAssignment(employeeId, ActiveGroupId) },
            schedules: schedules);

        return (fixture.Manager, employeeId, schedules, rows);
    }

    private static async Task<IReadOnlyList<EmployeeDaySchedule>> GenerateRowsAsync(
        Guid employeeId, IEmployeeDayScheduleRepository schedules, IReadOnlyList<EmployeeAssignment> assignments)
    {
        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) },
            new[] { NewActiveGroup() },
            assignments,
            schedules: schedules);

        StubExistingRows(schedules, Array.Empty<EmployeeDaySchedule>());
        var inserted = new List<EmployeeDaySchedule>();
        await schedules.InsertAsync(Arg.Do<EmployeeDaySchedule>(inserted.Add), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await fixture.Manager.GenerateAsync(new[] { employeeId }, Workday.AddDays(-2), Workday.AddDays(2));
        return inserted;
    }

    private static void StubExistingRows(IEmployeeDayScheduleRepository schedules, IReadOnlyCollection<EmployeeDaySchedule> rows)
        => schedules.GetListByEmployeesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(rows.ToList());

    private static (ScheduleManager Manager, Guid EmployeeId, DateOnly BlockedDay, IEmployeeDayScheduleRepository Schedules) BuildManagerWithBlockedDay(IReadOnlyList<ClosedRange>? closedRanges = null)
    {
        var employeeId = Guid.NewGuid();
        // 周休日被考勤组覆盖为工作日但不指定班次，触发 ScheduleOverrideShiftRequired
        var blockingOverride = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.AttendanceGroup, ActiveGroupId, RestDay, ScheduleOverrideKind.ScheduledWorkday, null, null);

        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) },
            new[] { NewActiveGroup() },
            new[] { ScheduleManagerFixture.NewAssignment(employeeId, ActiveGroupId) },
            overrides: new[] { blockingOverride },
            closedRanges: closedRanges);

        return (fixture.Manager, employeeId, RestDay, fixture.Schedules);
    }

    private static (ScheduleManager Manager, Guid CorruptedEmployeeId, Guid CleanEmployeeId, DateOnly From, DateOnly To) BuildManagerWithCorruptedAnchor()
    {
        var corruptedEmployeeId = Guid.NewGuid();
        var cleanEmployeeId = Guid.NewGuid();
        var corruptedGroupId = Guid.NewGuid();

        var corruptedPattern = WorkPattern.Cycle(new Guid?[] { ScheduleManagerFixture.DayShiftId, null }, new DateOnly(2026, 4, 27));
        ScheduleManagerFixture.CorruptAnchorDate(corruptedPattern);
        var corruptedGroup = new AttendanceGroup(corruptedGroupId, null, "CG", "基准日损坏组", corruptedPattern, ScheduleManagerFixture.StandardOvertimeRules());

        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(corruptedEmployeeId), ScheduleManagerFixture.NewEmployee(cleanEmployeeId) },
            new[] { corruptedGroup, NewActiveGroup() },
            new[] { ScheduleManagerFixture.NewAssignment(corruptedEmployeeId, corruptedGroupId), ScheduleManagerFixture.NewAssignment(cleanEmployeeId, ActiveGroupId) });

        return (fixture.Manager, corruptedEmployeeId, cleanEmployeeId, RestDay.AddDays(-2), RestDay.AddDays(2));
    }

    private static AttendanceGroup NewActiveGroup() => ScheduleManagerFixture.NewWeeklyGroup(ActiveGroupId, "AG", "活跃组");

    [Fact]
    public async Task Probe_Reports_A_Configured_Punch_Window_That_The_Next_Day_Clipped()
    {
        // 班次上的「不伸进次日」校验只保证同班次相邻日不重叠；这里前一天上夜班、后一天上日班，两个合法窗口仍会重叠
        var nightShiftId = Guid.NewGuid();
        var night = Shift.CreateFixed(nightShiftId, null, "NIGHT", "夜班",
            new[] { new CheckInSegment(0, TimeSpan.FromHours(20), TimeSpan.FromHours(26)), new CheckInSegment(1, TimeSpan.FromHours(28), TimeSpan.FromHours(32)) }, 0, 0);
        night.SetPunchWindow(TimeSpan.FromHours(18), TimeSpan.FromHours(38));       // 次日 14:00
        var day = ScheduleManagerFixture.NewDayShift().SetPunchWindow(TimeSpan.FromHours(6), TimeSpan.FromHours(23.5));

        var employeeId = Guid.NewGuid();
        var group = ScheduleManagerFixture.NewWeeklyGroup(ActiveGroupId, "G1", "组");
        var nightDay = Workday.AddDays(-1);
        var fixture = ScheduleManagerFixture.Build(
            new[] { ScheduleManagerFixture.NewEmployee(employeeId) }, new[] { group },
            new[] { ScheduleManagerFixture.NewAssignment(employeeId, ActiveGroupId) },
            overrides: new[] { new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, employeeId, nightDay, ScheduleOverrideKind.ScheduledWorkday, nightShiftId, null) },
            shiftCatalog: new[] { day, night });

        var issues = await fixture.Manager.ProbeConfigurationAsync(new[] { employeeId }, nightDay.AddDays(-1), Workday.AddDays(1));

        var clipped = issues.Single(i => i.ErrorCode == AttendanceErrorCodes.SchedulePunchWindowClipped);
        clipped.Date.ShouldBe(nightDay);
        // 错误码文案已经把原因说完；再给 Detail 只会在配置异常页上多出一串没有本地化的枚举名
        clipped.Detail.ShouldBeNull();
    }
}

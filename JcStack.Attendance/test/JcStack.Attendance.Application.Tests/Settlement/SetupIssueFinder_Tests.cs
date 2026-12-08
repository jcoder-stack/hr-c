using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Volo.Abp.Settings;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class SetupIssueFinder_Tests
{
    private static readonly Guid EmployeeId = Guid.NewGuid();
    // 第二名员工只用来撑住「候选人不止一个」这个前提，本身不触发任何问题类型——
    // 探针若被挪回员工循环里逐个调，单人夹具测不出「调用次数随人数变化」这个回归
    private static readonly Guid OtherEmployeeId = Guid.NewGuid();
    private static readonly Guid AttendanceGroupId = Guid.NewGuid();
    private static readonly Guid OtherAttendanceGroupId = Guid.NewGuid();
    private const string AttendanceGroupName = "A 组";
    private const string OtherAttendanceGroupName = "B 组";
    private const string IgnoredRuleName = "外包";
    private static readonly DateOnly PeriodFrom = new(2026, 8, 1);
    private static readonly DateOnly PeriodTo = new(2026, 8, 31);
    private static readonly DateOnly BlockedDay = new(2026, 8, 10);
    private static readonly DateOnly PendingFrom = new(2026, 8, 1);
    private static readonly DateOnly PendingTo = new(2026, 8, 20);

    [Fact]
    public async Task Finder_Reports_NoSchedule_For_An_Employee_Who_Is_Only_Covered_By_The_Default_Group_And_Left_No_Other_Trace()
    {
        // 默认组配置时全部在职员工都是排班目标；刚入职还没打过卡的人排班坏了，不进候选集就一行也报不出来
        var days = Enumerable.Range(0, PeriodTo.DayNumber - PeriodFrom.DayNumber + 1).Select(i => PeriodFrom.AddDays(i)).ToList();
        var (issues, _, _) = await RunFinderAsync(Array.Empty<EmployeeAssignment>(), Array.Empty<ScheduleConfigurationIssue>(),
            missingScheduleDays: days, defaultGroupId: AttendanceGroupId);

        issues.ShouldContain(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.NoSchedule);
        issues.ShouldNotContain(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.NoAssignment);
    }

    [Fact]
    public async Task Finder_Does_Not_Report_An_Assignment_Gap_When_An_Active_Default_Group_Bridges_It()
    {
        // 分配从周期中段才生效，前半段没有任何指向活跃组的分配；活跃默认组兜底那段日子，不是断档
        var midPeriodStart = PeriodFrom.AddDays(10);
        var lateAssignment = new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, midPeriodStart, null, AssignmentSource.Manual, null);
        var (issues, _, _) = await RunFinderAsync(new[] { lateAssignment }, Array.Empty<ScheduleConfigurationIssue>(), defaultGroupId: AttendanceGroupId);

        issues.ShouldNotContain(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.AssignmentGap);
    }

    [Fact]
    public async Task Finder_Counts_Missing_Schedule_Days_Only_Up_To_The_Leave_Date()
    {
        // 分配覆盖整个周期，员工离职日在第 19 天：离职日之后不在职，缺排班只算到离职日
        var assignment = new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, PeriodFrom, null, AssignmentSource.Manual, null);
        var leftEmployee = new Employee(EmployeeId, null, "E").Terminate(PeriodFrom.AddDays(18));
        var days = Enumerable.Range(0, PeriodTo.DayNumber - PeriodFrom.DayNumber + 1).Select(i => PeriodFrom.AddDays(i)).ToList();
        var (issues, _, _) = await RunFinderAsync(new[] { assignment }, Array.Empty<ScheduleConfigurationIssue>(),
            missingScheduleDays: days, employeeOverride: leftEmployee);

        var issue = issues.Single(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.NoSchedule);
        issue.MissingDays.ShouldBe(19);
    }

    [Fact]
    public async Task Finder_Does_Not_Report_Missing_Schedules_For_A_Left_Employee_Whom_Only_The_Default_Group_Would_Cover()
    {
        // 状态已是离职（离职日还没到）且没有任何分配的人不是生成目标——地平线窗口就把他排除在外，
        // 这里若算成默认组已覆盖，会报出一条永远补不上的 NoSchedule
        var days = Enumerable.Range(0, PeriodTo.DayNumber - PeriodFrom.DayNumber + 1).Select(i => PeriodFrom.AddDays(i)).ToList();
        var leftEmployee = new Employee(EmployeeId, null, "E").Terminate(PeriodTo);

        var (issues, _, _) = await RunFinderAsync(Array.Empty<EmployeeAssignment>(), Array.Empty<ScheduleConfigurationIssue>(),
            missingScheduleDays: days, defaultGroupId: AttendanceGroupId, employeeOverride: leftEmployee, employeeHasPunches: true);

        var own = issues.Where(i => i.EmployeeId == EmployeeId).ToList();
        own.ShouldNotContain(i => i.Type == SetupIssueType.NoSchedule);
        // 默认组兜不住他，这段日子确实没人管辖：报断档，让 HR 去补分配或改状态
        var gap = own.Single(i => i.Type == SetupIssueType.AssignmentGap);
        gap.GapFrom.ShouldBe(PeriodFrom);
        gap.GapTo.ShouldBe(PeriodTo);
    }

    [Fact]
    public async Task Finder_Reports_Probe_Results_One_Row_Per_Cause_And_Detail_And_Stale_Rows_Apart()
    {
        // 那天有分配管辖、生成器解析不出来：不管库里有没有旧排班行，都要报出来。
        // 同一个人可能因为不同原因被挡住，混成一行就看不出该修哪个；同一错误码但定位信息不同（两个不同的缺失班次 Id）本就是不同根因；
        // 过期行与解析失败是两种病：一个重排就好，一个要改配置
        var (issues, probeFailed, scheduleManager) = await FindWithProbeResultAsync(
            new ScheduleConfigurationIssue(EmployeeId, BlockedDay, AttendanceErrorCodes.ScheduleOverrideShiftRequired),
            new ScheduleConfigurationIssue(EmployeeId, BlockedDay.AddDays(1), AttendanceErrorCodes.ScheduleOverrideShiftRequired),
            new ScheduleConfigurationIssue(EmployeeId, BlockedDay.AddDays(3), AttendanceErrorCodes.ShiftNotFound, Guid.NewGuid().ToString()),
            new ScheduleConfigurationIssue(EmployeeId, BlockedDay.AddDays(5), AttendanceErrorCodes.ShiftNotFound, Guid.NewGuid().ToString()),
            new ScheduleConfigurationIssue(EmployeeId, BlockedDay.AddDays(7), AttendanceErrorCodes.ScheduleStale, "Changed=ShiftId"));

        // 标记要能分辨「探针跑了、没问题」和「探针没跑」，不能恒为 true
        probeFailed.ShouldBeFalse();
        var blocked = issues.Where(i => i.Type == SetupIssueType.ScheduleBlocked).ToList();
        blocked.Count.ShouldBe(3);
        var overrideIssue = blocked.Single(i => i.ErrorCode == AttendanceErrorCodes.ScheduleOverrideShiftRequired);
        overrideIssue.MissingDays.ShouldBe(2);
        overrideIssue.GapFrom.ShouldBe(BlockedDay);
        overrideIssue.GapTo.ShouldBe(BlockedDay.AddDays(1));
        blocked.Where(i => i.ErrorCode == AttendanceErrorCodes.ShiftNotFound).Select(r => r.Detail).Distinct().Count().ShouldBe(2);
        var stale = issues.Single(i => i.Type == SetupIssueType.ScheduleStale);
        stale.ErrorCode.ShouldBe(AttendanceErrorCodes.ScheduleStale);
        stale.Detail.ShouldBe("Changed=ShiftId");
        // 探针是对全体候选人一次性调用，不是逐员工循环——否则热路径开销会随人数线性放大
        await scheduleManager.Received(1).ProbeConfigurationAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(c => c.ToHashSet().SetEquals(new[] { EmployeeId, OtherEmployeeId })),
            Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Finder_Folds_Non_Contiguous_Blocked_Days_Of_The_Same_Cause_Into_One_Row_With_The_Segment_Count()
    {
        // 组级故障只坏工作日，周末把连续段打断；按段展开会让一个根因摊成几百行，HR 反而看不出是同一处配置
        var firstRunFrom = new DateOnly(2026, 8, 3);
        var secondRunFrom = new DateOnly(2026, 8, 10);
        var probeResult = Enumerable.Range(0, 5).Select(i => firstRunFrom.AddDays(i))
            .Concat(Enumerable.Range(0, 5).Select(i => secondRunFrom.AddDays(i)))
            .Select(d => new ScheduleConfigurationIssue(EmployeeId, d, AttendanceErrorCodes.ScheduleOverrideShiftRequired))
            .ToArray();

        var (issues, _, _) = await FindWithProbeResultAsync(probeResult);

        var row = issues.Single(i => i.Type == SetupIssueType.ScheduleBlocked);
        row.GapFrom.ShouldBe(firstRunFrom);
        row.GapTo.ShouldBe(new DateOnly(2026, 8, 14));
        row.MissingDays.ShouldBe(10);
        row.Segments.ShouldBe(2);
    }

    [Fact]
    public async Task Finder_Still_Reports_The_Other_Signals_When_The_Probe_Itself_Fails()
    {
        // 探针是诊断工具，它自己坏了不该把整个巡检（乃至工作台）拖成 500；其余三类信号不依赖它
        var gapDay = new DateOnly(2026, 8, 10);
        var before = new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, PeriodFrom, gapDay.AddDays(-1), AssignmentSource.Manual, null);
        var after = new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, gapDay.AddDays(1), PeriodTo, AssignmentSource.Manual, null);

        var (issues, probeFailed, _) = await RunFinderAsync(new[] { before, after }, Array.Empty<ScheduleConfigurationIssue>(),
            probeException: new InvalidOperationException("probe boom"));

        issues.ShouldContain(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.AssignmentGap);
        issues.ShouldNotContain(i => i.Type == SetupIssueType.ScheduleBlocked);
        probeFailed.ShouldBeTrue();
    }

    [Fact]
    public async Task Finder_Runs_The_Probe_When_Filtering_By_ScheduleStale()
    {
        // 过期行只有探针算得出来；按这个类型过滤时若跳过探针，页面会恒显示「没有过期排班」
        var (issues, _, scheduleManager) = await RunFinderAsync(null,
            new[] { new ScheduleConfigurationIssue(EmployeeId, BlockedDay, AttendanceErrorCodes.ScheduleStale, "Changed=ShiftId") },
            typeFilter: SetupIssueType.ScheduleStale);

        issues.ShouldAllBe(i => i.Type == SetupIssueType.ScheduleStale);
        issues.Count.ShouldBe(1);
        await scheduleManager.Received(1).ProbeConfigurationAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(c => c.ToHashSet().SetEquals(new[] { EmployeeId, OtherEmployeeId })),
            Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Finder_Splits_Non_Contiguous_Assignment_Gaps_Into_Separate_Rows()
    {
        // 三段分配前后衔接，中间各留一天没人管：8-10 与 8-25 是两个独立断档，不是一段横跨 16 天的区间
        var firstGapDay = new DateOnly(2026, 8, 10);
        var secondGapDay = new DateOnly(2026, 8, 25);
        var before = new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, PeriodFrom, firstGapDay.AddDays(-1), AssignmentSource.Manual, null);
        var middle = new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, firstGapDay.AddDays(1), secondGapDay.AddDays(-1), AssignmentSource.Manual, null);
        var after = new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, secondGapDay.AddDays(1), PeriodTo, AssignmentSource.Manual, null);

        var (issues, _, _) = await FindWithAssignmentsAsync(before, middle, after);

        var gaps = issues.Where(i => i.Type == SetupIssueType.AssignmentGap).OrderBy(i => i.GapFrom).ToList();
        gaps.Count.ShouldBe(2);
        gaps[0].GapFrom.ShouldBe(firstGapDay); gaps[0].GapTo.ShouldBe(firstGapDay); gaps[0].MissingDays.ShouldBe(1);
        gaps[1].GapFrom.ShouldBe(secondGapDay); gaps[1].GapTo.ShouldBe(secondGapDay); gaps[1].MissingDays.ShouldBe(1);
    }

    [Fact]
    public async Task Finder_Does_Not_Report_Gaps_Or_Missing_Schedules_Inside_A_Closed_Period()
    {
        // 封账周期里的排班已经改不了，三类信号要么都报、要么都不报；只静音一类会让 HR 把 0 读成「没问题」
        var closedFrom = new DateOnly(2026, 8, 10);
        var closedTo = new DateOnly(2026, 8, 15);
        var gapDay = new DateOnly(2026, 8, 12);
        var missingScheduleDay = new DateOnly(2026, 8, 14);
        var before = new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, PeriodFrom, gapDay.AddDays(-1), AssignmentSource.Manual, null);
        var after = new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, gapDay.AddDays(1), PeriodTo, AssignmentSource.Manual, null);

        var (issues, _, _) = await RunFinderAsync(new[] { before, after }, Array.Empty<ScheduleConfigurationIssue>(),
            closedRanges: new[] { new ClosedRange(closedFrom, closedTo, "period") }, missingScheduleDays: new[] { missingScheduleDay });

        issues.Where(i => i.EmployeeId == EmployeeId && i.Type is SetupIssueType.AssignmentGap or SetupIssueType.NoSchedule).ShouldBeEmpty();
    }

    [Fact]
    public async Task Finder_Still_Reports_Gaps_On_The_Open_Days_Of_A_Partially_Closed_Period()
    {
        // 只跳封账的那几天，不能把整个周期一起静音
        var closedFrom = new DateOnly(2026, 8, 10);
        var closedTo = new DateOnly(2026, 8, 13);
        var gapFrom = new DateOnly(2026, 8, 10);
        var gapTo = new DateOnly(2026, 8, 16);
        var before = new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, PeriodFrom, gapFrom.AddDays(-1), AssignmentSource.Manual, null);
        var after = new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, gapTo.AddDays(1), PeriodTo, AssignmentSource.Manual, null);

        var (issues, _, _) = await RunFinderAsync(new[] { before, after }, Array.Empty<ScheduleConfigurationIssue>(),
            closedRanges: new[] { new ClosedRange(closedFrom, closedTo, "period") });

        var gap = issues.Single(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.AssignmentGap);
        gap.GapFrom.ShouldBe(closedTo.AddDays(1));
        gap.GapTo.ShouldBe(gapTo);
    }

    [Fact]
    public async Task Finder_Does_Not_Report_A_Rule_Mismatch_Before_The_WeCom_Rule_Start_Date()
    {
        // 起始日以前按花名册定组是有意的：只报起始日起与企微规则对不上的日子
        var switchDay = new DateOnly(2026, 8, 16);
        var start = new DateOnly(2026, 8, 21);
        var spans = new[]
        {
            new EmployeeRuleSpan(Guid.NewGuid(), null, EmployeeId, AttendanceGroupName, PeriodFrom, switchDay.AddDays(-1)),
            new EmployeeRuleSpan(Guid.NewGuid(), null, EmployeeId, OtherAttendanceGroupName, switchDay, PeriodTo)
        };

        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), ruleSpans: spans, weComRuleFrom: start);

        var mismatch = issues.Single(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.AssignmentRuleMismatch);
        mismatch.GapFrom.ShouldBe(start);
        mismatch.MissingDays.ShouldBe(11);
    }

    [Fact]
    public async Task Finder_Reports_A_Rule_Mismatch_For_The_Days_The_Observed_Rule_Points_At_Another_Group()
    {
        // 企微在月中把人换到了 B 组，系统里还是整月 A 组的一条分配：后半月每天的分配都与观测到的规则对不上
        var switchDay = new DateOnly(2026, 8, 16);
        var spans = new[]
        {
            new EmployeeRuleSpan(Guid.NewGuid(), null, EmployeeId, AttendanceGroupName, PeriodFrom, switchDay.AddDays(-1)),
            new EmployeeRuleSpan(Guid.NewGuid(), null, EmployeeId, OtherAttendanceGroupName, switchDay, PeriodTo)
        };

        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), ruleSpans: spans);

        var mismatch = issues.Single(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.AssignmentRuleMismatch);
        mismatch.GapFrom.ShouldBe(switchDay);
        mismatch.GapTo.ShouldBe(PeriodTo);
        mismatch.MissingDays.ShouldBe(16);
        mismatch.RuleName.ShouldBe(OtherAttendanceGroupName);
        mismatch.AssignedGroupName.ShouldBe(AttendanceGroupName);
    }

    [Fact]
    public async Task Unregistered_Rule_Days_Include_The_Days_A_Span_Carries_Forward()
    {
        // 企微规则分配生成时，观测断档与最后一段之后的日子沿用前一段的规则；这些日子同样没有对应，要一起报
        const string unknownRuleName = "C 组";
        var spans = new[]
        {
            new EmployeeRuleSpan(Guid.NewGuid(), null, EmployeeId, unknownRuleName, new DateOnly(2026, 7, 20), new DateOnly(2026, 7, 25)),
            new EmployeeRuleSpan(Guid.NewGuid(), null, EmployeeId, AttendanceGroupName, new DateOnly(2026, 8, 11), new DateOnly(2026, 8, 12))
        };

        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), ruleSpans: spans);

        var unknown = issues.Where(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.UnknownRuleName).ShouldHaveSingleItem();
        unknown.GapFrom.ShouldBe(PeriodFrom);
        unknown.GapTo.ShouldBe(new DateOnly(2026, 8, 10));
    }

    [Fact]
    public async Task Finder_Does_Not_Report_A_Rule_Mismatch_For_A_Rule_Name_No_Group_Answers_To()
    {
        // 规则名在对应表里没有登记时说不出「该分到哪个组」，只能报 UnknownRuleName 让 HR 先登记对应
        const string unknownRuleName = "C 组";
        var spans = new[] { new EmployeeRuleSpan(Guid.NewGuid(), null, EmployeeId, unknownRuleName, PeriodFrom, PeriodTo) };

        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), ruleSpans: spans);

        var own = issues.Where(i => i.EmployeeId == EmployeeId).ToList();
        own.ShouldNotContain(i => i.Type == SetupIssueType.AssignmentRuleMismatch);
        own.ShouldContain(i => i.Type == SetupIssueType.UnknownRuleName);
    }

    [Fact]
    public async Task Finder_Does_Not_Report_A_Rule_Mismatch_When_The_Assignments_Already_Follow_The_Switch()
    {
        var switchDay = new DateOnly(2026, 8, 16);
        var spans = new[]
        {
            new EmployeeRuleSpan(Guid.NewGuid(), null, EmployeeId, AttendanceGroupName, PeriodFrom, switchDay.AddDays(-1)),
            new EmployeeRuleSpan(Guid.NewGuid(), null, EmployeeId, OtherAttendanceGroupName, switchDay, PeriodTo)
        };
        var employeeAssignments = new[]
        {
            new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, PeriodFrom, switchDay.AddDays(-1), AssignmentSource.Manual, null),
            new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, OtherAttendanceGroupId, switchDay, null, AssignmentSource.Manual, null)
        };

        var (issues, _, _) = await RunFinderAsync(employeeAssignments, Array.Empty<ScheduleConfigurationIssue>(), ruleSpans: spans);

        issues.ShouldNotContain(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.AssignmentRuleMismatch);
    }

    [Fact]
    public async Task Finder_Compares_The_Rule_With_The_Assignment_That_Actually_Wins_That_Day()
    {
        // 花名册把人放在 A 组，一条标签规则恰好写的是企微那边的 B 组；排班按花名册走，企微与系统其实不一致
        var spans = new[] { new EmployeeRuleSpan(Guid.NewGuid(), null, EmployeeId, OtherAttendanceGroupName, PeriodFrom, PeriodTo) };
        var employeeAssignments = new[]
        {
            new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, PeriodFrom, null, AssignmentSource.Roster, null),
            new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, OtherAttendanceGroupId, PeriodFrom, null, AssignmentSource.TagRule, null)
        };

        var (issues, _, _) = await RunFinderAsync(employeeAssignments, Array.Empty<ScheduleConfigurationIssue>(), ruleSpans: spans);

        var mismatch = issues.Single(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.AssignmentRuleMismatch);
        mismatch.AssignedGroupName.ShouldBe(AttendanceGroupName);
        mismatch.AssignedSource.ShouldBe(AssignmentSource.Roster);
        mismatch.MissingDays.ShouldBe(31);
    }

    [Fact]
    public async Task Finder_Reports_The_Default_Group_As_The_Source_When_No_Assignment_Covers_The_Day()
    {
        var spans = new[] { new EmployeeRuleSpan(Guid.NewGuid(), null, EmployeeId, OtherAttendanceGroupName, PeriodFrom, PeriodTo) };

        var (issues, _, _) = await RunFinderAsync(Array.Empty<EmployeeAssignment>(), Array.Empty<ScheduleConfigurationIssue>(),
            ruleSpans: spans, defaultGroupId: AttendanceGroupId);

        var mismatch = issues.Single(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.AssignmentRuleMismatch);
        mismatch.AssignedSource.ShouldBe(AssignmentSource.DefaultGroup);
    }

    [Fact]
    public async Task Employee_Filter_Reaches_Every_Candidate_Query()
    {
        // 单人月历只要一个人的结果；候选集查询不带上过滤集合就得全表扫完再取交集
        var filter = new[] { EmployeeId };
        FinderDoubles? doubles = null;

        await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), employeeFilter: filter, inspect: d => doubles = d);

        await doubles!.Punches.Received(1).GetEmployeeIdsWithPunchesAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>(), filter, Arg.Any<CancellationToken>());
        await doubles.Leaves.Received(1).GetEmployeeIdsAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), filter, Arg.Any<CancellationToken>());
        await doubles.Outings.Received(1).GetEmployeeIdsAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), filter, Arg.Any<CancellationToken>());
        await doubles.Trips.Received(1).GetEmployeeIdsAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), filter, Arg.Any<CancellationToken>());
        await doubles.Schedules.Received(1).GetEmployeeIdsWithScheduleAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), filter, Arg.Any<CancellationToken>());
        await doubles.Horizon.Received(1).GetScheduledEmployeeIdsAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<Guid?>(), filter);
    }

    [Theory]
    // 花名册写的组名在对应表里没有，这个月就没有花名册分配；此人也没有其他分配、没有默认组，照样要报出来
    [InlineData("不存在的组", true)]
    // 登记为忽略是 HR 有意不按它分组，不算没对上
    [InlineData(IgnoredRuleName, false)]
    public async Task Finder_Reports_A_Roster_Member_Without_Any_Roster_Assignment_As_Unmatched_Unless_The_Name_Is_Ignored(string rosterGroupName, bool reported)
    {
        var e = new Employee(EmployeeId, null, "E").MarkOnRosterMonth(PeriodFrom).SetRosterProfile("990101", null, null, null, rosterGroupName);
        var (issues, _, _) = await RunFinderAsync(Array.Empty<EmployeeAssignment>(), Array.Empty<ScheduleConfigurationIssue>(),
            employeeOverride: e, rosterMonths: new[] { PeriodFrom });

        var rows = issues.Where(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.RosterGroupUnmatched).ToList();
        if (!reported)
        {
            rows.ShouldBeEmpty();
            return;
        }
        var row = rows.ShouldHaveSingleItem();
        row.RosterGroupName.ShouldBe(rosterGroupName);
        row.MissingDays.ShouldBe(31);
    }

    [Fact]
    public async Task Finder_Reports_An_Active_Employee_Last_Seen_On_An_Earlier_Roster_As_Not_In_Roster()
    {
        var e = new Employee(EmployeeId, null, "E").MarkOnRosterMonth(PeriodFrom.AddMonths(-1));
        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), employeeOverride: e, rosterMonths: new[] { PeriodFrom });

        issues.ShouldContain(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.NotInRoster);
    }

    [Fact]
    public async Task Finder_Reports_No_Roster_Issues_When_The_Month_Has_No_Roster_Import()
    {
        var e = new Employee(EmployeeId, null, "E");
        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), employeeOverride: e, rosterMonths: Array.Empty<DateOnly>());

        issues.ShouldNotContain(i => i.Type == SetupIssueType.NotInRoster || i.Type == SetupIssueType.RosterGroupUnmatched);
    }

    [Fact]
    public async Task Finder_Does_Not_Report_Unmatched_For_A_Roster_Member_With_A_Roster_Assignment()
    {
        var e = new Employee(EmployeeId, null, "E").MarkOnRosterMonth(PeriodFrom);
        var roster = new[] { new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, PeriodFrom, null, AssignmentSource.Roster, null) };
        var (issues, _, _) = await RunFinderAsync(roster, Array.Empty<ScheduleConfigurationIssue>(), employeeOverride: e, rosterMonths: new[] { PeriodFrom });

        issues.ShouldNotContain(i => i.EmployeeId == EmployeeId && (i.Type == SetupIssueType.RosterGroupUnmatched || i.Type == SetupIssueType.NotInRoster));
    }

    [Fact]
    public async Task Finder_Only_Reports_The_Later_Month_When_The_Period_Spans_Two_Roster_Months()
    {
        // 周期跨月（7/26～8/25），员工最后一次出现在 7 月花名册；7 月那几天不报，只报 8 月缺席的部分
        var periodFrom = new DateOnly(2026, 7, 26);
        var periodTo = new DateOnly(2026, 8, 25);
        var julyMonth = new DateOnly(2026, 7, 1);
        var augustMonth = new DateOnly(2026, 8, 1);
        var period = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", periodFrom, periodTo);
        var e = new Employee(EmployeeId, null, "E").MarkOnRosterMonth(julyMonth);
        // 花名册分配整段覆盖周期：7 月那几天有它兜底，不报 RosterGroupUnmatched；8 月不在花名册上，覆没覆盖分配都要报 NotInRoster
        var roster = new[] { new EmployeeAssignment(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, periodFrom, null, AssignmentSource.Roster, null) };

        var (issues, _, _) = await RunFinderAsync(roster, Array.Empty<ScheduleConfigurationIssue>(), employeeOverride: e,
            rosterMonths: new[] { julyMonth, augustMonth }, periodOverride: period);

        var own = issues.Where(i => i.EmployeeId == EmployeeId).ToList();
        own.ShouldNotContain(i => i.Type == SetupIssueType.RosterGroupUnmatched);
        var row = own.Single(i => i.Type == SetupIssueType.NotInRoster);
        row.GapFrom.ShouldBe(new DateOnly(2026, 8, 1));
        row.GapTo.ShouldBe(periodTo);
    }

    [Fact]
    public async Task Finder_Reports_Only_The_Still_Pending_Account_Among_Several_With_Staged_Rows_In_Range()
    {
        // yance9 已被 HR 忽略：暂存行还在，但账号本身不再需要处理，不该占一行让 HR 反复看到
        var pending = new[]
        {
            new PendingAccountRange("yance8", 2, new DateOnly(2026, 8, 3), new DateOnly(2026, 8, 20)),
            new PendingAccountRange("yance9", 1, new DateOnly(2026, 8, 5), new DateOnly(2026, 8, 5))
        };
        var yance8 = new UnboundAccount(Guid.NewGuid(), null, "yance8", new[] { "张三" }, PendingFrom, PendingTo, UnboundAccountReason.NotInRoster);
        var yance9 = new UnboundAccount(Guid.NewGuid(), null, "yance9", new[] { "李四" }, PendingFrom, PendingTo, UnboundAccountReason.NotInRoster).Ignore();
        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(),
            pendingAccounts: pending, unboundAccounts: new[] { yance8, yance9 });

        var row = issues.Single(i => i.Type == SetupIssueType.UnboundAccountSkipped);
        row.WeComAccount.ShouldBe("yance8");
        row.EmployeeId.ShouldBeNull();
        row.PendingRowCount.ShouldBe(2);
        row.SeenNames.ShouldBe(new[] { "张三" });
        row.GapFrom.ShouldBe(new DateOnly(2026, 8, 3));
        row.GapTo.ShouldBe(new DateOnly(2026, 8, 20));
    }

    [Fact]
    public async Task Finder_Does_Not_Report_Pending_Accounts_When_Filtered_To_A_Single_Employee()
    {
        // 单人视图/部门筛选看的是某个人，与具体人无关的账号级问题不该混进来
        var pending = new[] { new PendingAccountRange("yance8", 2, new DateOnly(2026, 8, 3), new DateOnly(2026, 8, 20)) };
        var yance8 = new UnboundAccount(Guid.NewGuid(), null, "yance8", new[] { "张三" }, PendingFrom, PendingTo, UnboundAccountReason.NotInRoster);
        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(),
            pendingAccounts: pending, unboundAccounts: new[] { yance8 }, employeeFilter: new[] { EmployeeId });

        issues.ShouldNotContain(i => i.Type == SetupIssueType.UnboundAccountSkipped);
    }

    private static DateTime Punch(int day) => new(2026, 8, day, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Finder_Reports_Punches_After_The_Roster_Leave_Date_As_One_Row_Per_Employee()
    {
        var leftEmployee = new Employee(EmployeeId, null, "E").Terminate(new DateOnly(2026, 8, 10));
        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), employeeOverride: leftEmployee,
            employeePunchesUtc: new[] { Punch(9), Punch(10), Punch(12), Punch(12), Punch(15) });

        var row = issues.Single(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.PunchAfterLeave);
        row.GapFrom.ShouldBe(new DateOnly(2026, 8, 12));
        row.GapTo.ShouldBe(new DateOnly(2026, 8, 15));
        row.MissingDays.ShouldBe(2);
    }

    [Fact]
    public async Task Finder_Reports_Punches_In_A_Leave_Gap()
    {
        var rehired = new Employee(EmployeeId, null, "E").CorrectHireDate(new DateOnly(2026, 1, 1))
            .Terminate(new DateOnly(2026, 8, 10)).Rehire(new DateOnly(2026, 8, 20));
        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), employeeOverride: rehired,
            employeePunchesUtc: new[] { Punch(10), Punch(12), Punch(15), Punch(20), Punch(21) });

        var row = issues.Single(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.PunchAfterLeave);
        row.GapFrom.ShouldBe(new DateOnly(2026, 8, 12));
        row.GapTo.ShouldBe(new DateOnly(2026, 8, 15));
        row.MissingDays.ShouldBe(2);
    }

    [Fact]
    public async Task Finder_Does_Not_Report_Punches_Before_The_First_Hire_Date()
    {
        var newcomer = new Employee(EmployeeId, null, "E").CorrectHireDate(new DateOnly(2026, 8, 20));
        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), employeeOverride: newcomer,
            employeePunchesUtc: new[] { Punch(12), Punch(21) });

        issues.ShouldNotContain(i => i.Type == SetupIssueType.PunchAfterLeave);
    }

    [Fact]
    public async Task Finder_Does_Not_Report_Punches_On_Or_Before_The_Leave_Date()
    {
        var leftEmployee = new Employee(EmployeeId, null, "E").Terminate(new DateOnly(2026, 8, 10));
        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), employeeOverride: leftEmployee,
            employeePunchesUtc: new[] { Punch(8), Punch(10) });

        issues.ShouldNotContain(i => i.Type == SetupIssueType.PunchAfterLeave);
    }

    [Fact]
    public async Task Finder_Does_Not_Count_Punches_After_Leave_On_Closed_Days()
    {
        var leftEmployee = new Employee(EmployeeId, null, "E").Terminate(new DateOnly(2026, 8, 10));
        var closed = new[] { new ClosedRange(new DateOnly(2026, 8, 11), new DateOnly(2026, 8, 13), "period") };
        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), closedRanges: closed, employeeOverride: leftEmployee,
            employeePunchesUtc: new[] { Punch(12) });
        issues.ShouldNotContain(i => i.Type == SetupIssueType.PunchAfterLeave);

        var (open, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), closedRanges: closed, employeeOverride: leftEmployee,
            employeePunchesUtc: new[] { Punch(12), Punch(15) });
        var row = open.Single(i => i.Type == SetupIssueType.PunchAfterLeave);
        row.GapFrom.ShouldBe(new DateOnly(2026, 8, 15));
        row.MissingDays.ShouldBe(1);
    }

    [Fact]
    public async Task Finder_Judges_Punches_After_Leave_By_Tenant_Local_Date()
    {
        var leftEmployee = new Employee(EmployeeId, null, "E").Terminate(new DateOnly(2026, 8, 10));
        var (issues, _, _) = await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), employeeOverride: leftEmployee,
            tenantZone: TimeZoneInfo.CreateCustomTimeZone("utc8", TimeSpan.FromHours(8), "utc8", "utc8"),
            employeePunchesUtc: new[] { new DateTime(2026, 8, 10, 16, 30, 0, DateTimeKind.Utc) });

        issues.Single(i => i.Type == SetupIssueType.PunchAfterLeave).GapFrom.ShouldBe(new DateOnly(2026, 8, 11));
    }

    [Fact]
    public async Task Finder_Does_Not_Look_For_Punches_After_Leave_When_Filtered_To_Another_Type()
    {
        var leftEmployee = new Employee(EmployeeId, null, "E").Terminate(new DateOnly(2026, 8, 10));
        await RunFinderAsync(null, Array.Empty<ScheduleConfigurationIssue>(), employeeOverride: leftEmployee, typeFilter: SetupIssueType.NoSchedule,
            employeePunchesUtc: new[] { Punch(12) },
            inspect: d => d.Punches.DidNotReceiveWithAnyArgs().GetListByEmployeesAsync(default!, default, default));
    }

    /// <summary>把 ScheduleManager 探针的返回结果配成给定值，其余协作者只提供让该员工被巡检到、且不产出别的问题类型所需的最小数据。</summary>
    private static Task<(List<SetupIssueDto> Issues, bool ProbeFailed, ScheduleManager ScheduleManager)> FindWithProbeResultAsync(params ScheduleConfigurationIssue[] probeResult)
        => RunFinderAsync(null, probeResult);

    /// <summary>把 EmployeeId 的分配配成给定值（用于制造断档），探针不返回任何问题。</summary>
    private static Task<(List<SetupIssueDto> Issues, bool ProbeFailed, ScheduleManager ScheduleManager)> FindWithAssignmentsAsync(params EmployeeAssignment[] employeeAssignments)
        => RunFinderAsync(employeeAssignments, Array.Empty<ScheduleConfigurationIssue>());

    [Theory]
    [InlineData(9, 28, false)]
    [InlineData(10, 2, true)]
    public async Task Finder_Decides_Not_In_Roster_By_Punches_Within_That_Roster_Month(int punchMonth, int punchDay, bool reported)
    {
        // 周期跨月（9/26～10/25），9/30 离职、只在 9 月花名册上：9 月的打卡不能让他在 10 月被报不在花名册
        var september = new DateOnly(2026, 9, 1);
        var october = new DateOnly(2026, 10, 1);
        var period = new AttendancePeriod(Guid.NewGuid(), null, "2026-10", new DateOnly(2026, 9, 26), new DateOnly(2026, 10, 25));
        var e = new Employee(EmployeeId, null, "E").CorrectHireDate(new DateOnly(2025, 1, 1)).Terminate(new DateOnly(2026, 9, 30)).MarkOnRosterMonth(september);

        var (issues, _, _) = await RunFinderAsync(Array.Empty<EmployeeAssignment>(), Array.Empty<ScheduleConfigurationIssue>(), employeeOverride: e,
            rosterMonths: new[] { september, october }, periodOverride: period,
            employeePunchesUtc: new[] { new DateTime(2026, punchMonth, punchDay, 9, 0, 0, DateTimeKind.Utc) });

        issues.Any(i => i.EmployeeId == EmployeeId && i.Type == SetupIssueType.NotInRoster).ShouldBe(reported);
    }

    private static async Task<(List<SetupIssueDto> Issues, bool ProbeFailed, ScheduleManager ScheduleManager)> RunFinderAsync(
        IReadOnlyList<EmployeeAssignment>? employeeAssignments, ScheduleConfigurationIssue[] probeResult,
        IReadOnlyList<ClosedRange>? closedRanges = null, IReadOnlyList<DateOnly>? missingScheduleDays = null, Exception? probeException = null,
        Guid? defaultGroupId = null, Employee? employeeOverride = null, bool employeeHasPunches = false, SetupIssueType? typeFilter = null,
        IReadOnlyList<EmployeeRuleSpan>? ruleSpans = null, IReadOnlyCollection<Guid>? employeeFilter = null, Action<FinderDoubles>? inspect = null,
        IReadOnlyList<DateOnly>? rosterMonths = null, AttendancePeriod? periodOverride = null,
        IReadOnlyList<PendingAccountRange>? pendingAccounts = null, IReadOnlyList<UnboundAccount>? unboundAccounts = null,
        IReadOnlyList<DateTime>? employeePunchesUtc = null, TimeZoneInfo? tenantZone = null, DateOnly? weComRuleFrom = null)
    {
        var period = periodOverride ?? new AttendancePeriod(Guid.NewGuid(), null, "2026-08", PeriodFrom, PeriodTo);

        var punches = Substitute.For<IPunchRecordRepository>();
        var leaves = Substitute.For<ILeaveRequestRepository>();
        var outings = Substitute.For<IOutingRequestRepository>();
        var trips = Substitute.For<IBusinessTripRequestRepository>();
        var assignments = Substitute.For<IEmployeeAssignmentRepository>();
        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        var employees = Substitute.For<IEmployeeRepository>();
        var departments = Substitute.For<IDepartmentRepository>();
        var groups = Substitute.For<IAttendanceGroupRepository>();
        var ruleSpanRepository = Substitute.For<IEmployeeRuleSpanRepository>();
        var tenantTimeZone = Substitute.For<ITenantTimeZoneProvider>();
        var scheduleManager = BuildScheduleManagerSubstitute();
        var horizon = Substitute.For<ScheduleHorizonManager>(
            Substitute.For<IEmployeeAssignmentRepository>(), Substitute.For<IAttendanceGroupRepository>(),
            Substitute.For<IEmployeeDayScheduleRepository>(), Substitute.For<IEmployeeRepository>(), Substitute.For<ISettingProvider>());

        // OtherEmployeeId 靠一条打卡记录进候选集（不进 assigned 集合），与 EmployeeId 走不同的入口，
        // 才能证明探针拿到的是全体候选人的并集，而不是巧合下同一份集合
        // 给了具体打卡时刻时按查询区间过滤，才能区分「这个自然月有没有打卡」
        punches.GetEmployeeIdsWithPunchesAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<IReadOnlyCollection<Guid>?>()).Returns(ci =>
        {
            var (from, to) = (ci.ArgAt<DateTime>(0), ci.ArgAt<DateTime>(1));
            var punchers = new List<Guid> { OtherEmployeeId };
            if (employeeHasPunches || (employeePunchesUtc?.Any(p => p >= from && p < to) ?? false)) punchers.Add(EmployeeId);
            return punchers;
        });
        leaves.GetEmployeeIdsAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<IReadOnlyCollection<Guid>?>()).Returns(new List<Guid>());
        outings.GetEmployeeIdsAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<IReadOnlyCollection<Guid>?>()).Returns(new List<Guid>());
        trips.GetEmployeeIdsAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<IReadOnlyCollection<Guid>?>()).Returns(new List<Guid>());
        schedules.GetEmployeeIdsWithScheduleAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<IReadOnlyCollection<Guid>?>()).Returns(new List<Guid>());
        horizon.GetDefaultGroupIdAsync().Returns(defaultGroupId);
        horizon.GetScheduledEmployeeIdsAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<Guid?>(), Arg.Any<IReadOnlyCollection<Guid>?>()).Returns(new List<Guid> { EmployeeId });

        // 两人都给足全周期分配 + 排班行，OtherEmployeeId 才不会意外触发 NoAssignment/AssignmentGap/NoSchedule；
        // EmployeeId 的分配可由调用方覆盖，默认是不留断档的全周期单条分配
        var employeeAssignmentList = employeeAssignments ?? new List<EmployeeAssignment> { new(Guid.NewGuid(), null, EmployeeId, AttendanceGroupId, PeriodFrom, null, AssignmentSource.Manual, null) };
        var otherAssignment = new EmployeeAssignment(Guid.NewGuid(), null, OtherEmployeeId, AttendanceGroupId, PeriodFrom, null, AssignmentSource.Manual, null);
        assignments.GetListByEmployeesInRangeAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>()).Returns(employeeAssignmentList.Concat(new[] { otherAssignment }).ToList());

        // 旧排班行仍然齐全：证明 ScheduleBlocked 不依赖库里有没有行，与 NoSchedule 是两件独立的事
        var days = Enumerable.Range(0, PeriodTo.DayNumber - PeriodFrom.DayNumber + 1).Select(i => PeriodFrom.AddDays(i)).ToList();
        List<EmployeeDaySchedule> RowsFor(Guid employeeId, IReadOnlyList<DateOnly>? skip = null) => days.Where(d => skip == null || !skip.Contains(d)).Select(d => new EmployeeDaySchedule(Guid.NewGuid(), null, employeeId, d,
            new ScheduleDecision(DayKind.ScheduledWorkday, AttendanceGroupId, null, AssignmentSource.Manual, ScheduleDecidedBy.Pattern,
                d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-8), d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(16)))).ToList();
        schedules.GetListByEmployeesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>()).Returns(RowsFor(EmployeeId, missingScheduleDays).Concat(RowsFor(OtherEmployeeId)).ToList());

        var employee = employeeOverride ?? new Employee(EmployeeId, null, "E");
        var otherEmployee = new Employee(OtherEmployeeId, null, "E2");
        employees.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<Employee> { employee, otherEmployee });
        // 巡检现在从花名册取本期在职员工，不只靠候选集另外六路信号推出来的人
        employees.GetListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<Employee> { employee, otherEmployee });

        departments.GetListAsync().Returns(new List<Department>());
        // AttendanceGroupId 本身要在组列表里：候选员工的分配都指向它，缺了它们就会被当成指向已删除的组
        var knownGroups = new List<AttendanceGroup> { NewActiveGroup(AttendanceGroupId, AttendanceGroupName), NewActiveGroup(OtherAttendanceGroupId, OtherAttendanceGroupName) };
        if (defaultGroupId.HasValue && defaultGroupId.Value != AttendanceGroupId) knownGroups.Add(NewActiveGroup(defaultGroupId.Value, "默认组"));
        groups.GetListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(knownGroups);
        ruleSpanRepository.GetListByEmployeesStartingByAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns((ruleSpans ?? Array.Empty<EmployeeRuleSpan>()).ToList());
        tenantTimeZone.GetAsync().Returns(tenantZone ?? TimeZoneInfo.Utc);
        punches.GetListByEmployeesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(ci =>
        {
            var (ids, from, to) = (ci.ArgAt<IReadOnlyCollection<Guid>>(0), ci.ArgAt<DateTime>(1), ci.ArgAt<DateTime>(2));
            return ids.Contains(EmployeeId)
                ? (employeePunchesUtc ?? Array.Empty<DateTime>()).Where(p => p >= from && p < to).Select(p => new PunchRecord(Guid.NewGuid(), null, EmployeeId, p, PunchSource.WeCom, PunchKind.Normal, "x" + p.Ticks, null, null)).ToList()
                : new List<PunchRecord>();
        });

        if (probeException != null)
            scheduleManager.ProbeConfigurationAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException<List<ScheduleConfigurationIssue>>(probeException));
        else
            scheduleManager.ProbeConfigurationAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
                .Returns(probeResult.ToList());

        var closedPeriods = Substitute.For<IClosedPeriodGuard>();
        closedPeriods.GetClosedRangesAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>()).Returns(closedRanges ?? Array.Empty<ClosedRange>());

        var importBatches = Substitute.For<IImportBatchRepository>();
        importBatches.GetHrRosterMonthsAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns((rosterMonths ?? Array.Empty<DateOnly>()).ToList());

        var pendingRows = Substitute.For<IPendingAccountRowRepository>();
        pendingRows.GetAccountsInRangeAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns((pendingAccounts ?? Array.Empty<PendingAccountRange>()).ToList());
        var unboundAccountRepository = Substitute.For<IUnboundAccountRepository>();
        unboundAccountRepository.GetListByAccountsAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns((unboundAccounts ?? Array.Empty<UnboundAccount>()).ToList());

        // 两个组的名字在规则对应表里一直有效、另有一个名字登记为忽略，规则段写组名就对应到那个组；别的名字都是未登记
        var mappingRepository = Substitute.For<IRuleGroupMappingRepository>();
        mappingRepository.GetListAsync(Arg.Any<CancellationToken>()).Returns(new List<RuleGroupMapping>
        {
            new(Guid.NewGuid(), null, AttendanceGroupName, AttendanceGroupId, AttendanceConsts.MinEffectiveDate, null),
            new(Guid.NewGuid(), null, OtherAttendanceGroupName, OtherAttendanceGroupId, AttendanceConsts.MinEffectiveDate, null),
            new(Guid.NewGuid(), null, IgnoredRuleName, null, AttendanceConsts.MinEffectiveDate, null)
        });
        var settings = Substitute.For<Volo.Abp.Settings.ISettingProvider>();
        settings.GetOrNullAsync(JcStack.Attendance.Settings.AttendanceSettings.WeComRuleAssignmentFrom).Returns(weComRuleFrom?.ToString("yyyy-MM-dd"));
        var ruleNameMatcher = new RuleNameMatcher(mappingRepository, ruleSpanRepository, settings);
        var logger = NullLogger<SetupIssueFinder>.Instance;
        // 这组用例不涉及标签规则：没有标签规则时冲突扫描直接返回空，替身给默认值即可
        var assignmentRules = Substitute.For<IAssignmentRuleRepository>();
        assignmentRules.GetTagRulesAsync(Arg.Any<CancellationToken>()).Returns(new List<AssignmentRule>());
        assignmentRules.GetDepartmentRulesAsync(Arg.Any<CancellationToken>()).Returns(new List<AssignmentRule>());
        var tagRepository = Substitute.For<IEmployeeTagRepository>();
        var tagMembers = Substitute.For<EmployeeTagMemberResolver>(Substitute.For<IEmployeeTagMemberRepository>(), employees, departments);
        var finder = new SetupIssueFinder(punches, leaves, outings, trips, assignments, schedules, employees, departments, groups, ruleSpanRepository,
            assignmentRules, tagRepository, tagMembers, ruleNameMatcher, tenantTimeZone, horizon, scheduleManager, closedPeriods, importBatches,
            pendingRows, unboundAccountRepository, Substitute.For<JcStack.Attendance.Sync.ISyncRunRepository>(),
            Substitute.For<JcStack.Attendance.Sync.IWeComMemberPresenceRepository>(), Substitute.For<Volo.Abp.Timing.IClock>(), logger);

        var scan = await finder.FindAsync(period, typeFilter, employeeFilter);
        inspect?.Invoke(new FinderDoubles(punches, leaves, outings, trips, schedules, horizon));
        return (scan.Items, scan.ProbeFailed, scheduleManager);
    }

    /// <summary>候选集查询用到的替身，供断言过滤集合有没有下推到仓储。</summary>
    private sealed record FinderDoubles(IPunchRecordRepository Punches, ILeaveRequestRepository Leaves, IOutingRequestRepository Outings,
        IBusinessTripRequestRepository Trips, IEmployeeDayScheduleRepository Schedules, ScheduleHorizonManager Horizon);

    private static AttendanceGroup NewActiveGroup(Guid id, string name)
        => new(id, null, "G" + id.ToString("N")[..6], name, WorkPattern.Weekly(Guid.NewGuid(), Array.Empty<DayOfWeek>()),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, null) });

    private static ScheduleManager BuildScheduleManagerSubstitute()
        => Substitute.For<ScheduleManager>(
            Substitute.For<IEmployeeAssignmentRepository>(),
            Substitute.For<IScheduleOverrideRepository>(),
            Substitute.For<IAttendanceGroupRepository>(),
            Substitute.For<IShiftRepository>(),
            Substitute.For<IHolidayCalendarRepository>(),
            Substitute.For<IEmployeeDayScheduleRepository>(),
            Substitute.For<IEmployeeRepository>(),
            Substitute.For<ISettingProvider>(),
            Substitute.For<ITenantTimeZoneProvider>(),
            Substitute.For<IClosedPeriodGuard>(),
            Substitute.For<ScheduleHorizonManager>(
                Substitute.For<IEmployeeAssignmentRepository>(), Substitute.For<IAttendanceGroupRepository>(),
                Substitute.For<IEmployeeDayScheduleRepository>(), Substitute.For<IEmployeeRepository>(), Substitute.For<ISettingProvider>()),
            (ShiftMatchEvidenceLoader)null!,
            Substitute.For<IScheduleGenerationLock>());
}

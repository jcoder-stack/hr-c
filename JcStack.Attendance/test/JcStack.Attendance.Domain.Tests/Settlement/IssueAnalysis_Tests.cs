using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>异常分析摆出来的事实必须与日结果、排班、日历对得上，HR 据此判断数字可不可信。</summary>
public class IssueAnalysis_Tests
{
    private static readonly DateOnly October5 = new(2026, 10, 5);
    private static readonly DateOnly October6 = new(2026, 10, 6);
    private static readonly DateOnly October8 = new(2026, 10, 8);
    private static readonly Guid Group = Guid.NewGuid();
    private static readonly Guid Shift = Guid.NewGuid();
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly Guid C = Guid.NewGuid();

    private static IssueAnalysisDay Day(Guid employeeId, DateOnly date, AttendanceIssueFlags flags = AttendanceIssueFlags.None, int punches = 4,
        bool hasRequest = false, DayKind kind = DayKind.ScheduledWorkday, SettlementMode mode = SettlementMode.System, Guid? shiftId = null)
        => new(employeeId, date, Group, shiftId ?? Shift, kind, mode, flags, 0, 0, 0, punches, hasRequest);

    private static List<IssueFact> Facts(IEnumerable<IssueAnalysisDay> days, IEnumerable<IssueMissingPunch>? missing = null, IEnumerable<IssueTrendMarker>? markers = null,
        Dictionary<(Guid, DateOnly), ScheduleDecidedBy>? decidedBy = null, HashSet<(Guid, DateOnly)>? pending = null, HashSet<(Guid, DateOnly)>? noRecord = null)
        => IssueAnalysis.Facts(days.ToList(), (missing ?? Array.Empty<IssueMissingPunch>()).ToList(), (markers ?? Array.Empty<IssueTrendMarker>()).ToList(),
            decidedBy ?? new(), pending ?? new(), noRecord ?? new());

    [Theory]
    [InlineData(DayKind.ScheduledWorkday, SettlementMode.System, true)]
    [InlineData(DayKind.RestDay, SettlementMode.System, false)]
    [InlineData(DayKind.PublicHoliday, SettlementMode.System, false)]
    [InlineData(DayKind.ScheduledWorkday, SettlementMode.PresumedPresent, false)]
    [InlineData(DayKind.ScheduledWorkday, SettlementMode.Manual, false)]
    public void Only_system_settled_workdays_count_as_scheduled(DayKind kind, SettlementMode mode, bool scheduled)
        => IssueAnalysis.IsScheduled(Day(A, October6, kind: kind, mode: mode)).ShouldBe(scheduled);

    [Fact]
    public void One_person_is_not_a_cluster_and_a_different_shift_is_a_different_cluster()
    {
        var days = new[]
        {
            Day(A, October6, AttendanceIssueFlags.MissingCheckIn), Day(B, October6, AttendanceIssueFlags.MissingCheckOut),
            Day(C, October6, AttendanceIssueFlags.MissingCheckIn, shiftId: Guid.NewGuid()), Day(A, October8, AttendanceIssueFlags.Late)
        };

        var cluster = IssueAnalysis.Clusters(days).ShouldHaveSingleItem();

        cluster.Cluster.ShouldBe(new IssueCluster(October6, Group, Shift, IssueAnalysisType.MissingPunch));
        cluster.Days.Count.ShouldBe(2);
    }

    [Fact]
    public void A_person_missing_both_cards_counts_once_and_types_are_counted_separately()
    {
        var counts = IssueAnalysis.CountPeople(new[]
        {
            Day(A, October6, AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.Late), Day(A, October8, AttendanceIssueFlags.MissingCheckOut),
            Day(B, October8, AttendanceIssueFlags.Absent)
        });

        counts[IssueAnalysisType.MissingPunch].ShouldBe(1);
        counts[IssueAnalysisType.Late].ShouldBe(1);
        counts[IssueAnalysisType.Absent].ShouldBe(1);
        counts[IssueAnalysisType.EarlyLeave].ShouldBe(0);
    }

    [Fact]
    public void Missing_punches_reports_the_most_common_set_of_missing_cards()
    {
        var both = AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut;
        var days = new[] { Day(A, October6, both), Day(B, October6, both), Day(C, October6, AttendanceIssueFlags.MissingCheckIn) };
        var missing = new[] { A, B }.SelectMany(e => new[]
        {
            new IssueMissingPunch(e, October6, 1, AttendanceIssueFlags.MissingCheckIn), new IssueMissingPunch(e, October6, 0, AttendanceIssueFlags.MissingCheckOut)
        }).Append(new IssueMissingPunch(C, October6, 0, AttendanceIssueFlags.MissingCheckIn));

        var fact = Facts(days, missing).Single(f => f.Kind == IssueFactKind.MissingPunches);

        fact.Count.ShouldBe(2);
        fact.MissingPunches.ShouldBe(new[] { new MissingPunchSlot(0, true), new MissingPunchSlot(1, false) });
        Facts(days[1..], missing).ShouldNotContain(f => f.Kind == IssueFactKind.MissingPunches);
    }

    [Fact]
    public void Punch_count_is_compared_with_other_days_of_the_same_shift_among_people_who_punched()
    {
        var missing = AttendanceIssueFlags.MissingCheckIn;
        var days = new[]
        {
            Day(A, October6, missing, punches: 2), Day(B, October6, missing, punches: 2), Day(C, October6, AttendanceIssueFlags.Absent, punches: 0),
            Day(A, October5, punches: 2), Day(A, October8, punches: 4), Day(B, October8, punches: 4), Day(C, October8, punches: 4),
            Day(C, October8, punches: 9, shiftId: Guid.NewGuid())
        };

        var fact = Facts(days).Single(f => f.Kind == IssueFactKind.PunchCount);

        fact.PunchCount.ShouldBe(2m);
        fact.UsualPunchCount.ShouldBe(4m);
    }

    [Fact]
    public void Markers_apply_only_on_their_own_day_and_shift_rules_only_to_that_shift()
    {
        var days = new[]
        {
            Day(A, October6, AttendanceIssueFlags.Late), Day(B, October6, AttendanceIssueFlags.Late),
            Day(A, October8, AttendanceIssueFlags.Late), Day(B, October8, AttendanceIssueFlags.Late)
        };
        var facts = Facts(days, markers: new[]
        {
            new IssueTrendMarker(October6, IssueTrendMarkerKind.GroupRules, Group, null),
            new IssueTrendMarker(October6, IssueTrendMarkerKind.ShiftRules, Group, "白班", Shift),
            new IssueTrendMarker(October6, IssueTrendMarkerKind.ShiftRules, Group, "夜班", Guid.NewGuid()),
            new IssueTrendMarker(October6, IssueTrendMarkerKind.Holiday, Guid.NewGuid(), "别的组的日历")
        });

        facts.Where(f => f.Cluster.Date == October6 && f.Kind != IssueFactKind.NoRequest).Select(f => (f.Kind, f.Name))
            .ShouldBe(new[] { (IssueFactKind.GroupRulesEffective, null), (IssueFactKind.ShiftRulesEffective, (string?)"白班") });
        facts.Where(f => f.Cluster.Date == October8).Select(f => f.Kind).ShouldBe(new[] { IssueFactKind.NoRequest });
    }

    [Fact]
    public void Requests_pending_requests_and_schedule_source_are_counted_by_people()
    {
        var days = new[] { Day(A, October6, AttendanceIssueFlags.Late, hasRequest: true), Day(B, October6, AttendanceIssueFlags.Late) };

        var facts = Facts(days, decidedBy: new() { [(B, October6)] = ScheduleDecidedBy.MatchedByDefault, [(C, October6)] = ScheduleDecidedBy.MatchedByDefault },
            pending: new() { (A, October6), (B, October6), (A, October8) });

        facts.Select(f => (f.Kind, f.Count)).ShouldBe(new[]
        {
            (IssueFactKind.MatchedByDefault, (int?)1), (IssueFactKind.HasRequest, 1), (IssueFactKind.PendingRequest, 2)
        });
    }

    [Fact]
    public void People_without_a_wecom_report_are_counted_only_on_that_days_absence_cluster()
    {
        var days = new[]
        {
            Day(A, October6, AttendanceIssueFlags.Absent | AttendanceIssueFlags.Late, punches: 0), Day(B, October6, AttendanceIssueFlags.Absent | AttendanceIssueFlags.Late, punches: 0),
            Day(C, October6, AttendanceIssueFlags.Absent, punches: 0),
            Day(A, October8, AttendanceIssueFlags.Absent, punches: 0), Day(B, October8, AttendanceIssueFlags.Absent, punches: 0)
        };

        var fact = Facts(days, noRecord: new() { (A, October6), (B, October6) }).Single(f => f.Kind == IssueFactKind.WeComNoRecord);

        fact.Cluster.ShouldBe(new IssueCluster(October6, Group, Shift, IssueAnalysisType.Absent));
        fact.Count.ShouldBe(2);
        Facts(days).ShouldNotContain(f => f.Kind == IssueFactKind.WeComNoRecord);
    }

    [Theory]
    [InlineData(false, 0, false, true)]
    [InlineData(true, 0, false, false)]
    [InlineData(false, 1, false, false)]
    [InlineData(false, 0, true, false)]
    public void Silent_needs_absence_with_no_punch_and_no_request_in_the_whole_period(bool hasPunchRecord, int punchCountOnOneDay, bool hasRequestOnOneDay, bool silent)
    {
        var days = new[] { Day(A, October6, AttendanceIssueFlags.Absent, punches: 0), Day(A, October8, punches: punchCountOnOneDay, hasRequest: hasRequestOnOneDay), Day(B, October6, punches: 0) };

        var result = IssueAnalysis.Silent(days, hasPunchRecord ? new HashSet<Guid> { A } : new HashSet<Guid>());

        result.ShouldBe(silent ? new[] { (A, 1) } : Array.Empty<(Guid, int)>());
    }
}

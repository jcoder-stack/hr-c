using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

/// <summary>异常分析的口径：哪些算应出勤、哪些异常集中在一起、当天查得到哪些事实、谁可能没登记。只列事实，不判断原因。</summary>
public static class IssueAnalysis
{
    /// <summary>「集中」的字面意思：至少两个人。不是业务门槛，排序才是。</summary>
    private const int ClusterMinPeople = 2;

    public static AttendanceIssueFlags FlagsOf(IssueAnalysisType type) => type switch
    {
        IssueAnalysisType.Absent => AttendanceIssueFlags.Absent,
        IssueAnalysisType.MissingPunch => AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut,
        IssueAnalysisType.Late => AttendanceIssueFlags.Late,
        IssueAnalysisType.EarlyLeave => AttendanceIssueFlags.EarlyLeave,
        IssueAnalysisType.ShiftMismatch => AttendanceIssueFlags.ShiftMismatch,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    /// <summary>应出勤只数系统核算的工作日：推定全勤、人工核算的人不会判出异常，算进分母会把占比压低。</summary>
    public static bool IsScheduled(IssueAnalysisDay day) => day is { Kind: DayKind.ScheduledWorkday, SettlementMode: SettlementMode.System };

    public static Dictionary<IssueAnalysisType, int> CountPeople(IReadOnlyCollection<IssueAnalysisDay> days)
        => Enum.GetValues<IssueAnalysisType>().ToDictionary(type => type,
            type => days.Where(d => Has(d, type)).Select(d => d.EmployeeId).Distinct().Count());

    public static List<(IssueCluster Cluster, List<IssueAnalysisDay> Days)> Clusters(IReadOnlyCollection<IssueAnalysisDay> days)
        => Enum.GetValues<IssueAnalysisType>()
            .SelectMany(type => days.Where(d => Has(d, type))
                .GroupBy(d => new IssueCluster(d.Date, d.AttendanceGroupId, d.ShiftId, type)))
            .Where(g => g.Count() >= ClusterMinPeople)
            .Select(g => (g.Key, g.ToList()))
            .ToList();

    /// <param name="markers">规则变化与日历标记，按日期与组（班次规则另按班次）对上集中的异常。</param>
    /// <param name="decidedBy">按默认班次、例外排班定下的那些人天。</param>
    /// <param name="pending">有审批中单据的人天。</param>
    /// <param name="noRecord">企微日报没有、且待处理的旷工人天。</param>
    public static List<IssueFact> Facts(IReadOnlyCollection<IssueAnalysisDay> days, IReadOnlyCollection<IssueMissingPunch> missing,
        IReadOnlyCollection<IssueTrendMarker> markers, IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleDecidedBy> decidedBy,
        IReadOnlySet<(Guid EmployeeId, DateOnly Date)> pending, IReadOnlySet<(Guid EmployeeId, DateOnly Date)> noRecord)
    {
        var missingByDay = missing.ToLookup(m => (m.EmployeeId, m.Date));
        var markersByDay = markers.ToLookup(m => (m.AttendanceGroupId, m.Date));
        var punched = days.Where(d => IsScheduled(d) && d.PunchCount > 0).ToLookup(d => (d.AttendanceGroupId, d.ShiftId));

        var facts = new List<IssueFact>();
        foreach (var (cluster, people) in Clusters(days))
        {
            if (cluster.Type == IssueAnalysisType.MissingPunch)
            {
                AddIfAny(facts, MissingPunches(cluster, people, missingByDay));
                AddIfAny(facts, PunchCounts(cluster, punched[(cluster.AttendanceGroupId, cluster.ShiftId)].ToList()));
            }
            if (cluster.AttendanceGroupId is { } groupId)
                facts.AddRange(markersByDay[(groupId, cluster.Date)]
                    .Where(m => m.Kind != IssueTrendMarkerKind.ShiftRules || m.ShiftId == cluster.ShiftId)
                    .Select(m => new IssueFact(cluster, KindOf(m.Kind), Name: m.Name)));

            foreach (var (source, kind) in ScheduleSources)
            {
                var count = people.Count(d => decidedBy.TryGetValue((d.EmployeeId, d.Date), out var by) && by == source);
                if (count > 0) facts.Add(new IssueFact(cluster, kind, count));
            }

            var withRequest = people.Count(d => d.HasRequest);
            facts.Add(withRequest == 0 ? new IssueFact(cluster, IssueFactKind.NoRequest) : new IssueFact(cluster, IssueFactKind.HasRequest, withRequest));
            var waiting = people.Count(d => pending.Contains((d.EmployeeId, d.Date)));
            if (waiting > 0) facts.Add(new IssueFact(cluster, IssueFactKind.PendingRequest, waiting));
            // 旷工的人同一天可能也在迟到等集中里，人数只在旷工那条说一次
            var unreported = cluster.Type == IssueAnalysisType.Absent ? people.Count(d => noRecord.Contains((d.EmployeeId, d.Date))) : 0;
            if (unreported > 0) facts.Add(new IssueFact(cluster, IssueFactKind.WeComNoRecord, unreported));
        }
        return facts;
    }

    /// <summary>可能没登记（离职、长假、账号没绑）的人：周期内有旷工、一张卡都没有、也没有任何单据时长。</summary>
    public static List<(Guid EmployeeId, int AbsentDays)> Silent(IReadOnlyCollection<IssueAnalysisDay> days, IReadOnlySet<Guid> employeesWithPunches)
        => days.GroupBy(d => d.EmployeeId)
            .Where(g => !employeesWithPunches.Contains(g.Key) && g.All(d => d is { PunchCount: 0, HasRequest: false }))
            .Select(g => (EmployeeId: g.Key, AbsentDays: g.Count(d => Has(d, IssueAnalysisType.Absent))))
            .Where(x => x.AbsentDays > 0)
            .OrderByDescending(x => x.AbsentDays)
            .ToList();

    private static readonly (ScheduleDecidedBy Source, IssueFactKind Kind)[] ScheduleSources =
    {
        (ScheduleDecidedBy.EmployeeOverride, IssueFactKind.EmployeeOverride),
        (ScheduleDecidedBy.GroupOverride, IssueFactKind.GroupOverride),
        (ScheduleDecidedBy.MatchedByDefault, IssueFactKind.MatchedByDefault)
    };

    private static bool Has(IssueAnalysisDay day, IssueAnalysisType type) => (day.Flags & FlagsOf(type)) != AttendanceIssueFlags.None;

    private static IssueFact? MissingPunches(IssueCluster cluster, List<IssueAnalysisDay> people, ILookup<(Guid, DateOnly), IssueMissingPunch> missing)
    {
        var top = people
            .Select(d => missing[(d.EmployeeId, d.Date)].SelectMany(Slots).OrderBy(s => s.SegmentIndex).ThenBy(s => s.IsCheckOut).ToList())
            .Where(slots => slots.Count > 0)
            .GroupBy(slots => string.Join(",", slots.Select(s => $"{s.SegmentIndex}{(s.IsCheckOut ? "o" : "i")}")))
            .Where(g => g.Count() >= ClusterMinPeople)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .FirstOrDefault();
        return top == null ? null : new IssueFact(cluster, IssueFactKind.MissingPunches, top.Count(), MissingPunches: top.First());
    }

    private static IEnumerable<MissingPunchSlot> Slots(IssueMissingPunch m)
    {
        if (m.Flags.HasFlag(AttendanceIssueFlags.MissingCheckIn)) yield return new MissingPunchSlot(m.SegmentIndex, false);
        if (m.Flags.HasFlag(AttendanceIssueFlags.MissingCheckOut)) yield return new MissingPunchSlot(m.SegmentIndex, true);
    }

    // 与本周期其他工作日的中位数比，不与相邻一天比：同一处配置问题常连着几天，前一天往往一样异常
    private static IssueFact? PunchCounts(IssueCluster cluster, List<IssueAnalysisDay> sameShift)
    {
        var today = sameShift.Where(d => d.Date == cluster.Date).Select(d => d.PunchCount).ToList();
        var others = sameShift.Where(d => d.Date != cluster.Date).Select(d => d.PunchCount).ToList();
        return today.Count == 0 || others.Count == 0 ? null
            : new IssueFact(cluster, IssueFactKind.PunchCount, PunchCount: Median(today), UsualPunchCount: Median(others));
    }

    private static decimal Median(List<int> values)
    {
        values.Sort();
        var middle = values.Count / 2;
        return values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2m;
    }

    private static IssueFactKind KindOf(IssueTrendMarkerKind kind) => kind switch
    {
        IssueTrendMarkerKind.GroupRules => IssueFactKind.GroupRulesEffective,
        IssueTrendMarkerKind.ShiftRules => IssueFactKind.ShiftRulesEffective,
        IssueTrendMarkerKind.MakeupWorkday => IssueFactKind.MakeupWorkday,
        IssueTrendMarkerKind.Holiday => IssueFactKind.CalendarHoliday,
        IssueTrendMarkerKind.StatutoryRestNotInCalendar => IssueFactKind.StatutoryRestNotInCalendar,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static void AddIfAny(List<IssueFact> facts, IssueFact? fact)
    {
        if (fact != null) facts.Add(fact);
    }
}

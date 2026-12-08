using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

/// <summary>某人某天：系统判旷工，企微却没有这个人这天的日报。</summary>
public sealed record WeComNoRecordDay(Guid EmployeeId, DateOnly Date, Guid? AttendanceGroupId, WeComNoRecordState State);

/// <summary>同一个人、同一状态、同一考勤组下连续的一段；Ongoing 表示终点是这个人最近一个可判的日子。</summary>
public sealed record WeComNoRecordSpan(Guid EmployeeId, Guid? AttendanceGroupId, DateOnly From, DateOnly To, bool Ongoing, IReadOnlyList<DateOnly> Dates);

/// <param name="Observed">任何来源的观测。</param>
/// <param name="ReportedDates">接口来源、任何人有日报的日期。</param>
/// <param name="PresentEmployees">绑定账号且未缺席的人。</param>
/// <param name="Corrections">生效中的纠正。</param>
public sealed record WeComNoRecordInput(
    IReadOnlyCollection<IssueAnalysisDay> Days,
    IReadOnlySet<(Guid EmployeeId, DateOnly Date)> Observed,
    IReadOnlySet<DateOnly> ReportedDates,
    IReadOnlySet<Guid> PresentEmployees,
    IReadOnlyCollection<AttendanceCorrection> Corrections,
    IReadOnlyList<ClosedRange> Closed,
    IReadOnlySet<Guid> SilentEmployees);

/// <param name="From">从哪天起没有日报，可能早于所查的区间；null 表示一直没有。</param>
public sealed record WeComReportGap(DateOnly? From);

/// <summary>企微没有日报的旷工日：判定、分段、日报缺口。</summary>
public static class WeComNoRecord
{
    /// <summary>逐人天判定；已有人工纠正（确认以外）的日子不列。</summary>
    public static List<WeComNoRecordDay> Judge(WeComNoRecordInput input)
    {
        var byEmployee = input.Corrections.ToLookup(c => c.EmployeeId);
        var result = new List<WeComNoRecordDay>();
        foreach (var day in input.Days.Where(d => IsCandidate(input, d)))
        {
            // 与确认接口的「已处理」同一口径：确认排班总与确认一起写，不算
            var covering = byEmployee[day.EmployeeId]
                .Where(c => c.DateFrom <= day.Date && day.Date <= c.DateTo && c.Kind != CorrectionKind.ConfirmSchedule).ToList();
            if (covering.Count == 0) result.Add(new WeComNoRecordDay(day.EmployeeId, day.Date, day.AttendanceGroupId, WeComNoRecordState.Pending));
            else if (covering.Any(c => c.Kind == CorrectionKind.Confirm)) result.Add(new WeComNoRecordDay(day.EmployeeId, day.Date, day.AttendanceGroupId, WeComNoRecordState.Confirmed));
        }
        return result;
    }

    /// <summary>把某状态的判定日按人合成连续段；排班工作日与所有候选日（有日报的）构成序列，其间的休息日与无日报日不打断。</summary>
    public static List<WeComNoRecordSpan> Spans(WeComNoRecordInput input, IReadOnlyCollection<WeComNoRecordDay> judged, WeComNoRecordState state)
    {
        var judgedByDay = judged.ToDictionary(j => (j.EmployeeId, j.Date));
        var spans = new List<WeComNoRecordSpan>();
        foreach (var person in input.Days.GroupBy(d => d.EmployeeId))
        {
            var sequence = person
                .Where(d => input.ReportedDates.Contains(d.Date) && (d.Kind == DayKind.ScheduledWorkday || IsCandidate(input, d)))
                .OrderBy(d => d.Date).ToList();

            var run = new List<WeComNoRecordDay>();
            for (var i = 0; i < sequence.Count; i++)
            {
                var member = judgedByDay.TryGetValue((person.Key, sequence[i].Date), out var j) && j.State == state ? j : null;
                if (member != null && (run.Count == 0 || run[^1].AttendanceGroupId == member.AttendanceGroupId)) run.Add(member);
                else
                {
                    Flush(spans, run, ongoing: false);
                    if (member != null) run.Add(member);
                }
            }
            Flush(spans, run, ongoing: run.Count > 0 && run[^1].Date == sequence[^1].Date);
        }
        return spans.OrderBy(s => s.From).ThenBy(s => s.EmployeeId).ToList();
    }

    /// <summary>null：日报还在，或没有可判日；From 为 null：一直没有；否则区间内有观测时是最后一次观测之后第一个可判日，没有时是 <paramref name="lastBefore"/> 的次日。</summary>
    /// <param name="lastBefore">区间之前最近的观测日。</param>
    public static WeComReportGap? ReportGap(IReadOnlyCollection<DateOnly> scheduledReportedDates, IReadOnlyCollection<DateOnly> observedDates, DateOnly? lastBefore)
    {
        if (scheduledReportedDates.Count == 0) return null;
        if (observedDates.Count == 0) return new WeComReportGap(lastBefore?.AddDays(1));
        var last = observedDates.Max();
        var after = scheduledReportedDates.Where(d => d > last).ToList();
        return after.Count == 0 ? null : new WeComReportGap(after.Min());
    }

    private static bool IsCandidate(WeComNoRecordInput input, IssueAnalysisDay d)
        => d is { AbsentMinutes: > 0, PunchCount: 0 }
           && !input.Observed.Contains((d.EmployeeId, d.Date))
           && input.ReportedDates.Contains(d.Date)
           && input.PresentEmployees.Contains(d.EmployeeId)
           && !input.SilentEmployees.Contains(d.EmployeeId)
           && !input.Closed.Covers(d.Date);

    private static void Flush(List<WeComNoRecordSpan> spans, List<WeComNoRecordDay> run, bool ongoing)
    {
        if (run.Count == 0) return;
        spans.Add(new WeComNoRecordSpan(run[0].EmployeeId, run[0].AttendanceGroupId, run[0].Date, run[^1].Date, ongoing, run.Select(r => r.Date).ToList()));
        run.Clear();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Schedule;

/// <summary>按当天第一张配上对、且那对卡都不是企微失效卡的上班卡落入的匹配时段挑选班次（没有这样的卡对时取第一张配上对的，都没配上对时取第一张）；没有能定班的上班卡时退而按单据与班段的重叠，
/// 再没有而当天有自己的卡时按默认班次判，什么都没有则挂起并取默认班次。
/// 早于 <c>previousShiftEndLocal</c>（前一天班次末段结束）的上班卡、以及与它们配对的下班卡属于前一天的班，不算这天的卡。</summary>
public static class ShiftMatcher
{
    public static ShiftMatchResult Match(DateOnly date, ShiftMatch config, Shift defaultShift, IReadOnlyDictionary<Guid, Shift> shifts, MatchEvidence evidence,
        DateTime? previousShiftEndLocal = null)
    {
        // 班段比对用当天生效的那一版班次
        defaultShift = defaultShift.AsOf(date);
        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var rangeStart = dayStart + config.RangeStart;
        var rangeEnd = dayStart + config.RangeEnd;
        // 夜班中途出去、凌晨回来的上班卡仍在前一天的班内，即使落进今天的白班时段也不能拿来定今天的班次
        var ownFrom = previousShiftEndLocal is { } prevEnd && prevEnd > rangeStart ? prevEnd : rangeStart;

        // 范围按左闭右开：次日凌晨属于上一个晚班的卡不会被次日当作首卡
        var inCandidate = evidence.CheckIns
            .Where(c => c.AtLocal >= ownFrom && c.AtLocal < rangeEnd)
            .OrderBy(c => c.AtLocal)
            .Select(c => (CheckIn: c, Candidate: config.CandidateAt(c.AtLocal - dayStart)))
            .Where(x => x.Candidate != null)
            .ToList();
        // 没配上对的孤立上班卡（如早上误打一张、晚上才来上整班）不代表这天上的班；都没配上对时只能按第一张定。
        // 早上误打的两张卡也会配成一对，企微多半把它们标失效：有不含失效卡的卡对时以它为准。
        // 失效卡不能直接丢掉——企微的失效来自企微排班，整晚卡都被标失效的真夜班只剩它们能定班
        var decided = inCandidate.FirstOrDefault(x => x.CheckIn.Paired && !x.CheckIn.PairHasInvalid);
        if (decided.Candidate == null) decided = inCandidate.FirstOrDefault(x => x.CheckIn.Paired);
        if (decided.Candidate == null) decided = inCandidate.FirstOrDefault();
        if (decided.Candidate is { } byPunch)
            return new ShiftMatchResult(byPunch.ShiftId, ScheduleDecidedBy.MatchedByPunch, decided.CheckIn.AtLocal);

        var requests = evidence.Requests.Where(r => r.AppliesOn(date)).ToArray();
        var timed = requests.Where(r => r.StartLocal.HasValue).ToArray();

        // 跨天长假先判：请到了次日的匹配范围里、又压住默认班次班段，这天就是默认班次。
        // 连续请假常从上班后几分钟才开始，默认班次只被压住九成多，而中班、晚班被压满，按比例会误定成它们
        if (timed.Any(r => (r.EndLocal == null || r.EndLocal > rangeEnd) && OverlapsSegments(r, dayStart, defaultShift)))
            return new ShiftMatchResult(defaultShift.Id, ScheduleDecidedBy.MatchedByRequest);

        // 用单据压住各候选班段的比例定班次：只看开始时刻会被跨天请假最后一天的傍晚短假带到晚班；
        // 用比例而非绝对分钟，整天被长假盖住时各候选都是 100%，取最早的时段，不会因晚班班段更长而偏向晚班
        var byOverlap = config.Candidates
            .Where(c => shifts.ContainsKey(c.ShiftId))
            .Select(c => (Candidate: c, Minutes: OverlapRatio(timed, dayStart, shifts[c.ShiftId].AsOf(date))))
            .Where(x => x.Minutes > 0)
            .OrderByDescending(x => x.Minutes).ThenBy(x => x.Candidate.WindowStart)
            .FirstOrDefault();
        if (byOverlap.Candidate != null)
            return new ShiftMatchResult(byOverlap.Candidate.ShiftId, ScheduleDecidedBy.MatchedByRequest);

        // 按天的单据没有时刻，按默认班次折算
        if (requests.Any(r => r.StartLocal == null && r.DateFrom <= date && date <= r.DateTo))
            return new ShiftMatchResult(defaultShift.Id, ScheduleDecidedBy.MatchedByRequest);

        // 有当天自己的卡、却没有能定班的上班卡（只打了下班卡，或上班卡落在所有时段之外）：人来过，按默认班次照常判，缺卡进异常，不悄悄挂起。
        // 与范围之前的上班卡配成对的下班卡是前一晚夜班的尾卡，不算这天的卡
        if (evidence.CheckIns.Any(c => c.AtLocal >= ownFrom && c.AtLocal < rangeEnd)
            || (evidence.CheckOuts ?? Array.Empty<MatchCheckOut>()).Any(o => o.AtLocal >= rangeStart && o.AtLocal < rangeEnd && !(o.PairedInLocal < ownFrom)))
            return new ShiftMatchResult(defaultShift.Id, ScheduleDecidedBy.MatchedByDefault);

        return new ShiftMatchResult(defaultShift.Id, ScheduleDecidedBy.MatchPending);
    }

    private static bool OverlapsSegments(MatchRequest r, DateTime dayStart, Shift shift)
        => shift.Type == ShiftType.Fixed
           && shift.Segments.Any(seg => r.StartLocal!.Value < dayStart + seg.End && (r.EndLocal ?? DateTime.MaxValue) > dayStart + seg.Start);

    /// <summary>单据区间并集压住班次各班段的比例（重叠分钟 / 班段总分钟）；弹性与自由班次没有固定班段，按 0 计。</summary>
    private static double OverlapRatio(MatchRequest[] timed, DateTime dayStart, Shift shift)
    {
        if (shift.Type != ShiftType.Fixed) return 0;
        var intervals = timed.Select(r => (From: r.StartLocal!.Value, To: r.EndLocal ?? DateTime.MaxValue)).OrderBy(x => x.From).ToList();
        var union = new List<(DateTime From, DateTime To)>();
        foreach (var x in intervals)
        {
            if (union.Count > 0 && x.From <= union[^1].To) union[^1] = (union[^1].From, x.To > union[^1].To ? x.To : union[^1].To);
            else union.Add(x);
        }
        double total = 0, scheduled = 0;
        foreach (var seg in shift.Segments)
        {
            var segStart = dayStart + seg.Start;
            var segEnd = dayStart + seg.End;
            scheduled += (segEnd - segStart).TotalMinutes;
            foreach (var u in union)
            {
                var from = u.From > segStart ? u.From : segStart;
                var to = u.To < segEnd ? u.To : segEnd;
                if (to > from) total += (to - from).TotalMinutes;
            }
        }
        return scheduled > 0 ? total / scheduled : 0;
    }
}

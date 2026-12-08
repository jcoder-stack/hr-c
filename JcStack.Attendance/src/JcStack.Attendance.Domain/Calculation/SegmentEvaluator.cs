using System;

namespace JcStack.Attendance.Calculation;

public static class SegmentEvaluator
{
    /// <summary><paramref name="interior"/> 是从该在岗时间、迟到 / 早退边缘里扣掉的申请覆盖：固定班传 <c>cov.All</c>；
    /// 弹性班传期望时段没净掉的那部分申请（<c>cov.All ∖ cov.LeaveAndTrip</c>）——请假 / 出差已经被期望时段的计算净掉，再扣一次会少算。
    /// <paramref name="fillMissing"/>：这段缺的卡按段边界补齐来算工时——缺卡照记，整段没卡也记缺卡而不记旷工。</summary>
    public static SegmentOutcome Evaluate(PlannedSegment seg, DateTime expectedStart, DateTime expectedEnd, SegmentMatch match, Coverage cov, IntervalSet interior, IntervalSet rest, AbsenceThresholds th, bool fillMissing = false)
    {
        var interval = seg.Interval;
        var segMinutes = IntervalSet.Of(interval).Subtract(rest).TotalMinutes;
        var flags = AttendanceIssueFlags.None;
        int delay = 0, advance = 0, late = 0, early = 0, absent = 0;
        var hasIn = match.CheckIn != null;
        var hasOut = match.CheckOut != null;
        var inAt = match.CheckIn?.PunchTimeUtc ?? default;
        var outAt = match.CheckOut?.PunchTimeUtc ?? default;
        var edgeIn = IntervalSet.Empty;
        var edgeOut = IntervalSet.Empty;
        var effectiveIn = inAt;
        var effectiveOut = outAt;

        // 该在岗的时间：期望时段去掉休息与申请覆盖。整段被申请盖住时既不记缺卡也不记旷工
        var required = Span(expectedStart, expectedEnd).Subtract(rest).Subtract(interior);

        if (!required.IsEmpty && !hasIn && !hasOut && fillMissing)
            flags |= AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut;
        else if (!required.IsEmpty && !hasIn && !hasOut)
        {
            // 整段一张卡都没有：全部未覆盖时间记旷工。缺卡是「打了一半」的标志，整段没打不算缺卡
            absent = Math.Min(required.TotalMinutes, segMinutes);
        }
        else if (!required.IsEmpty)
        {
            if (!hasIn) flags |= AttendanceIssueFlags.MissingCheckIn;
            else
            {
                // 进卡落在覆盖时段内时以覆盖开始时刻计到岗
                effectiveIn = cov.All.SkipBackwardFrom(inAt);
                // 迟到只认紧邻进卡的那一段缺口：期望起点到进卡之间若被申请隔开，隔开之前的部分不是迟到，留给下面记旷工
                edgeIn = LastRun(Span(expectedStart, effectiveIn).Subtract(interior));
                delay = edgeIn.Subtract(rest).TotalMinutes;
                (late, var absentIn, var isLate) = Band(delay, th.LateToleranceMinutes, th.LateGrace, th.LateStep, segMinutes);
                absent += absentIn;
                if (isLate) flags |= AttendanceIssueFlags.Late;
            }
            if (!hasOut) flags |= AttendanceIssueFlags.MissingCheckOut;
            else
            {
                // 出卡后紧接覆盖到段末（如外出）不算早退；出卡之后到应下班之间没被申请盖住的时间都是提前走，
                // 中间隔着午休或一段请假也一样——下班一侧的缺口记早退，上班一侧的才记旷工
                effectiveOut = cov.All.SkipForwardFrom(outAt);
                edgeOut = Span(effectiveOut, expectedEnd).Subtract(interior);
                advance = edgeOut.Subtract(rest).TotalMinutes;
                (early, var absentOut, var isEarly) = Band(advance, th.EarlyLeaveToleranceMinutes, th.EarlyGrace, th.EarlyStep, segMinutes);
                absent += absentOut;
                if (isEarly) flags |= AttendanceIssueFlags.EarlyLeave;
            }

            // 上班一侧既不在岗、也不挨着进卡的缺口记旷工。只打一张卡时，缺的那张对应的整片时间归缺卡标志管，不记旷工
            var residue = required
                .Subtract(hasIn && hasOut ? Span(inAt, outAt) : IntervalSet.Empty)
                .Subtract(edgeIn)
                .Subtract(edgeOut)
                // 打卡落在申请覆盖内、有效时刻被跳到覆盖之外时，跨过的那一截是批了的申请块，不是旷工
                .Subtract(hasIn ? Span(effectiveIn, inAt) : IntervalSet.Empty)
                .Subtract(hasOut ? Span(outAt, effectiveOut) : IntervalSet.Empty);
            if (hasIn && !hasOut) residue = residue.Subtract(Span(inAt, interval.End));
            if (!hasIn && hasOut) residue = residue.Subtract(Span(interval.Start, outAt));
            absent = Math.Min(absent + residue.TotalMinutes, segMinutes);
        }
        if (absent > 0) flags |= AttendanceIssueFlags.Absent;

        var (from, to) = (hasIn ? inAt : interval.Start, hasOut ? outAt : interval.End);
        var present = (hasIn && hasOut) || fillMissing ? Span(from, to).Intersect(interval).Subtract(rest) : IntervalSet.Empty;
        var work = present.Subtract(cov.LeaveTime).TotalMinutes + cov.WorkingRequests.Intersect(interval).Subtract(rest).Subtract(present).TotalMinutes;

        return new SegmentOutcome(seg.Index, interval.Start, interval.End, expectedStart, expectedEnd, match.CheckIn?.PunchTimeUtc, match.CheckOut?.PunchTimeUtc,
            work, delay, advance, late, early, absent, flags);
    }

    /// <summary>三档：容忍内正常；宽限内记迟到/早退分钟；超宽限不记迟到/早退，按步长向上取整折算旷工并以段分钟封顶；宽限为空则永不折算。</summary>
    public static (int Recorded, int Absent, bool Flag) Band(int delta, int tolerance, int? grace, int? step, int segMinutes)
    {
        if (delta <= tolerance) return (0, 0, false);
        if (!FoldsIntoAbsence(delta, tolerance, grace, step)) return (delta, 0, true);
        var ladder = (int)Math.Ceiling(delta / (double)step!.Value) * step.Value;
        return (0, Math.Min(ladder, segMinutes), false);
    }

    /// <summary>这段迟到 / 早退会不会被整段折成旷工。折算之后段上只剩「记录 0、旷工若干」，
    /// 而旷工还混着别处来的缺口，光看结果分不出折算发生过——要向 HR 解释「迟到为什么显示 —」就得单独问一次。
    /// 与 <see cref="Band"/> 共用同一个判据，免得解释和判罚各说各话。</summary>
    public static bool FoldsIntoAbsence(int delta, int tolerance, int? grace, int? step)
        => delta > tolerance && grace != null && step != null && delta > grace.Value;

    private static IntervalSet Span(DateTime from, DateTime to) => from < to ? IntervalSet.Of(new UtcInterval(from, to)) : IntervalSet.Empty;

    private static IntervalSet LastRun(IntervalSet runs) => runs.IsEmpty ? runs : IntervalSet.Of(runs[runs.Count - 1]);
}

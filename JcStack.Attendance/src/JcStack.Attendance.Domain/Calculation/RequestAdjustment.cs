using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Calculation;

/// <param name="MinimumMinutes">原因含起步时给出配置的起步时长。</param>
/// <param name="RoundingMinutes">原因含取整时给出步长。</param>
/// <param name="ChainMinutes">原因含合算起步时给出整串在班内的分钟。</param>
/// <param name="MinimumHalfDays">原因含按天计时给出按天起步的半天数（1 = 0.5 天、2 = 1 天）。</param>
/// <param name="OutsideShiftMinutes">原因含班外照单据计入时给出计入的班外分钟。</param>
public sealed record RequestAdjustmentResult(IReadOnlyList<RequestAdjustmentReason> Reasons, int? MinimumMinutes, int? RoundingMinutes, RoundingMode? RoundingMode, int? ChainMinutes = null, int? MinimumHalfDays = null,
    int? OutsideShiftMinutes = null);

public static class RequestAdjustment
{
    private static readonly RequestAdjustmentResult Unexplained = new(new[] { RequestAdjustmentReason.Unexplained }, null, null, null);

    /// <summary>按当前口径解释一张申请当天为何不是原始时长；两者相等且时刻不零碎时返回空，按当前口径推不出原因时给 Unexplained，不能让被折算的单消失。
    /// <paramref name="fragmentedTime"/> 为真时零碎排在原因最前，两者相等也返回：数字没变，但单据时刻值得核对。
    /// 相连请假的非首张与跨天单核算时不起步，从数字反推：采用时长超过取整值才算起步。
    /// <paramref name="chainMinutes"/> 是核算时记下的整串分钟：有它时起步是整串合算的，只有整串该补的也没补满才算受空余时间限制。
    /// <paramref name="statedPreferred"/> 是核算时记下的「HR 确认以企微时长为准」，它决定了采用时长，其余口径不再列。
    /// <paramref name="outsideShiftMinutes"/> 是核算时记下的班外照单据计入的分钟：原始与采用时长都含它；取整按整张单推，起步按班内部分推，再在最后补一条。</summary>
    public static RequestAdjustmentResult? Explain(int raw, int effective, DurationPolicy? policy, int? chainMinutes = null, bool fragmentedTime = false, bool statedPreferred = false,
        int outsideShiftMinutes = 0)
    {
        if (outsideShiftMinutes <= 0 || statedPreferred) return ExplainInShift(raw, effective, policy, chainMinutes, fragmentedTime, statedPreferred);
        // 取整按整张单取一次：采用时长正好是整张单的取整值时是取整，否则（起步抬得更多）按班内部分推
        var inShift = policy is { HalfDayUnit: false } && effective != raw && effective == policy.WithoutMinimum.Apply(raw)
            ? WithFragmented(new RequestAdjustmentResult(new[] { RequestAdjustmentReason.Rounding }, null, policy.RoundingMinutes, policy.RoundingMode), fragmentedTime)
            : ExplainInShift(raw - outsideShiftMinutes, effective - outsideShiftMinutes, policy, chainMinutes, fragmentedTime, statedPreferred);
        var outside = RequestAdjustmentReason.OutsideShift;
        return inShift == null
            ? new RequestAdjustmentResult(new[] { outside }, null, null, null, OutsideShiftMinutes: outsideShiftMinutes)
            : inShift with { Reasons = inShift.Reasons.Append(outside).ToList(), OutsideShiftMinutes = outsideShiftMinutes };
    }

    private static RequestAdjustmentResult? ExplainInShift(int raw, int effective, DurationPolicy? policy, int? chainMinutes, bool fragmentedTime, bool statedPreferred)
    {
        if (raw == effective) return fragmentedTime ? new RequestAdjustmentResult(new[] { RequestAdjustmentReason.FragmentedTime }, null, null, null) : null;
        var explained = statedPreferred
            ? new RequestAdjustmentResult(new[] { RequestAdjustmentReason.StatedChosen }, null, null, null)
            : ExplainAdjustment(raw, effective, policy, chainMinutes);
        return WithFragmented(explained, fragmentedTime);
    }

    private static RequestAdjustmentResult WithFragmented(RequestAdjustmentResult explained, bool fragmentedTime)
        => fragmentedTime ? explained with { Reasons = explained.Reasons.Prepend(RequestAdjustmentReason.FragmentedTime).ToList() } : explained;

    private static RequestAdjustmentResult ExplainAdjustment(int raw, int effective, DurationPolicy? policy, int? chainMinutes)
    {
        if (policy == null) return new RequestAdjustmentResult(new[] { RequestAdjustmentReason.Unconfigured }, null, null, null);
        // 按天计量只有起步会改时长，抬到多少取决于当天的班段，这里不反推；没有起步却不等，是口径在核算后改过
        if (policy.HalfDayUnit)
            return effective > raw && policy.MinimumHalfDays > 0
                ? new RequestAdjustmentResult(new[] { RequestAdjustmentReason.HalfDay }, null, null, null, MinimumHalfDays: policy.MinimumHalfDays)
                : Unexplained;

        var rounded = policy.WithoutMinimum.Apply(raw);
        // 采用时长低于取整值、或高于取整值而当前口径的起步够不到它：核算后口径被改过，现口径解释不了
        if (effective < rounded || (effective > rounded && policy.MinimumMinutes <= rounded)) return Unexplained;
        var reasons = new List<RequestAdjustmentReason>();
        if (rounded != raw) reasons.Add(RequestAdjustmentReason.Rounding);
        var raised = effective > rounded;
        var chained = raised && chainMinutes > raw;
        if (chained)
        {
            reasons.Add(RequestAdjustmentReason.ContiguousMinimum);
            if (effective < policy.Apply(raw, chainMinutes!.Value - raw)) reasons.Add(RequestAdjustmentReason.MinimumLimited);
        }
        else if (raised)
        {
            reasons.Add(RequestAdjustmentReason.Minimum);
            if (effective < policy.MinimumMinutes) reasons.Add(RequestAdjustmentReason.MinimumLimited);
        }
        if (reasons.Count == 0) return Unexplained;
        return new RequestAdjustmentResult(reasons, raised ? policy.MinimumMinutes : null,
            rounded != raw ? policy.RoundingMinutes : null, rounded != raw ? policy.RoundingMode : null, chained ? chainMinutes : null);
    }
}

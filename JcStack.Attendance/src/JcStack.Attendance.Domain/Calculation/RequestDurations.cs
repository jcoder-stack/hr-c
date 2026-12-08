using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

public static class RequestDurations
{
    public static (IReadOnlyList<AppliedRequestOutcome> Applied, int Leave, int Outing, int Trip) Compute(CalculationInput input, DayTimeline t, Coverage cov, List<WarningOutcome> warnings)
    {
        var applied = new List<AppliedRequestOutcome>();
        int leave = 0, outing = 0, trip = 0;
        // 起步抬出来的分钟必须是当天确实空着的班内时间：一天的请假、外出、出差合起来不超过班次
        var budget = Math.Max(0, t.ScheduledMinutes - Cap(t, IntervalSet.From(cov.ByRequest.Values.SelectMany(x => x)).Intersect(BaseSet(t, deductLunch: true)).TotalMinutes));

        // 同一段时间先按请假：出差、外出期间请了假，请假的时段记请假，出差、外出只记其余时段
        var leaveAccumulated = IntervalSet.Empty;
        foreach (var l in input.Leaves)
        {
            if (!input.LeaveRules.TryGetValue(l.LeaveType, out var rule))
            {
                rule = LeaveRule.Unconfigured;
                if (!warnings.Any(w => w.Code == WarningCodes.PolicyMissing && w.Message == l.LeaveType.ToString()))
                    warnings.Add(new WarningOutcome(WarningCodes.PolicyMissing, l.LeaveType.ToString()));
            }
            var cover = cov.ByRequest[l.Id];
            WarnOverlap(warnings, cover, leaveAccumulated, l.Id);
            // 相连的几张请假算一次：起步只算在整串最早的那张上，按整串时长判断；按天计量的假每张各按半天计，不并串
            var chain = rule.Duration.HalfDayUnit ? null : cov.LeaveChains.GetValueOrDefault(l.Id);
            var noMinimum = chain != null ? chain.SpansDays || chain.AnchorId != l.Id : CoverageBuilder.SpansDays(t, l);
            var policy = noMinimum ? rule.Duration.WithoutMinimum : rule.Duration;
            // 整串取整只取一次：最早那张按整串时长取整，其余各张按实际
            var roundAsChain = chain is { MemberCount: > 1, SpansDays: false };
            if (roundAsChain && chain!.AnchorId != l.Id) policy = policy.WithoutRounding;
            int raw, eff, whole, rounded;
            var freeHalfDay = t.IsFree && l.Granularity != RequestGranularity.Hourly;
            if (freeHalfDay) { whole = eff = policy.Apply(raw = FreeHalfDays(t, cover), dayMinutes: t.ScheduledMinutes); rounded = policy.Rounded(raw); }
            else (raw, eff, whole, rounded) = Effective(t, policy, cover.Intersect(BaseSet(t, policy)), leaveAccumulated, chain?.Cover.Intersect(BaseSet(t, policy)),
                roundAsChain && chain!.AnchorId == l.Id);
            // 按天计量的起步：至少半天时碰到的半天按那个半天的实际班内时长整段计（上午短下午长时各按各的），至少一天时整天计
            if (DayUnitTarget(t, policy, cover) is { } target) eff = Math.Max(raw, Cap(t, target.Subtract(leaveAccumulated).TotalMinutes));
            eff = WithinBudget(rounded, eff, ref budget);
            // 起步按整张单算：班外分钟先用来补起步，补不满的才由起步抬，不能起步抬满之后再叠上班外
            // 一张单一天最多按当天班次工时计（同 Cap）：单据写到 19:30 的整天假仍是一天工时，不因班外照计而超过
            var outside = Math.Min(OutsideShiftMinutes(t, l, policy, cover, leaveAccumulated), Math.Max(0, t.ScheduledMinutes - raw));
            // 取整按整张单（班内加班外）取一次，与企微申报时长一致；相连请假已按整串取整，不再叠
            if (outside > 0) { raw += outside; eff = Math.Max(eff, roundAsChain ? raw : policy.Rounded(raw)); }
            // HR 在假勤对比里确认以企微为准：按企微统计时长原样计入，不起步、不取整、不扣午休；封顶到没被占的时间由 AttendanceCalculator 在算完打卡后做
            var statedPreferred = StatedChosen(input, t, l);
            int? systemMinutes = statedPreferred ? eff : null;
            if (statedPreferred) eff = StatedMinutes(t, l);
            Warn(warnings, t, cover);
            WarnFreeShiftCrossDay(warnings, t, l, cover);
            int? chainMinutes = chain is { MemberCount: > 1 } && !noMinimum && !freeHalfDay ? whole : null;
            applied.Add(new AppliedRequestOutcome(AppliedRequestKind.Leave, l.Id, l.LeaveType, raw, eff, chainMinutes, FragmentedEdge(input, t, l), statedPreferred, systemMinutes, outside)); leave += eff;
            leaveAccumulated = leaveAccumulated.Union(cover);
        }
        var tripPolicy = Resolve(input.TripPolicy, nameof(RequestKind.BusinessTrip), warnings);
        var tripAccumulated = IntervalSet.Empty;
        foreach (var b in input.Trips)
        {
            var cover = cov.ByRequest[b.Id];
            WarnOverlap(warnings, cover, tripAccumulated, b.Id);
            var policy = b.DateFrom != b.DateTo ? tripPolicy.WithoutMinimum : tripPolicy;
            int raw, eff;
            // 自由打卡班的出差按自然日半天计，没有班内时段可扣，请假占掉的部分按当天剩下的时长封顶
            if (t.IsFree) eff = policy.Apply(raw = Math.Min(FreeHalfDays(t, cover), Math.Max(0, t.ScheduledMinutes - leave - trip)));
            else (raw, eff, _, _) = Effective(t, policy, cover.Intersect(BaseSet(t, policy)), cov.LeaveRequested.Union(tripAccumulated));
            eff = WithinBudget(policy.Rounded(raw), eff, ref budget);
            Warn(warnings, t, cover);
            applied.Add(new AppliedRequestOutcome(AppliedRequestKind.BusinessTrip, b.Id, null, raw, eff)); trip += eff;
            tripAccumulated = tripAccumulated.Union(cover);
        }
        var outingPolicy = Resolve(input.OutingPolicy, nameof(RequestKind.Outing), warnings);
        var outingAccumulated = IntervalSet.Empty;
        foreach (var o in input.Outings)
        {
            var cover = cov.ByRequest[o.Id];
            WarnOverlap(warnings, cover, outingAccumulated, o.Id);
            WarnKindOverlap(warnings, cover, cov.Trip, o.Id);
            var policy = CoverageBuilder.SpansDays(t, o.StartUtc, o.EndUtc) ? outingPolicy.WithoutMinimum : outingPolicy;
            var (raw, eff, _, _) = Effective(t, policy, cover.Intersect(BaseSet(t, policy)), cov.LeaveRequested.Union(cov.Trip).Union(outingAccumulated));
            eff = WithinBudget(policy.Rounded(raw), eff, ref budget);
            Warn(warnings, t, cover);
            applied.Add(new AppliedRequestOutcome(AppliedRequestKind.Outing, o.Id, null, raw, eff)); outing += eff;
            outingAccumulated = outingAccumulated.Union(cover);
        }
        return (applied, leave, outing, trip);
    }

    /// <summary>口径开了「班外照单据计入」时，落在一天内、按时刻请的假在当天上班前、下班后的分钟（弹性班按到岗顺延后的上下班）；
    /// 别的请假已占的不重复计。班内的午休、休息段与段间空档不在这里，照旧不计。起步按班内部分判断，取整按班内加班外的整张单。</summary>
    private static int OutsideShiftMinutes(DayTimeline t, LeaveRequest l, DurationPolicy policy, IntervalSet cover, IntervalSet occupied)
    {
        if (!policy.CountOutsideShift || policy.HalfDayUnit || t.IsFree || l.Granularity != RequestGranularity.Hourly || CoverageBuilder.SpansDays(t, l)) return 0;
        return cover.Subtract(IntervalSet.Of(t.Nominal)).Subtract(occupied).TotalMinutes;
    }

    /// <summary>以企微为准只对按时刻、落在一天内的单生效；跨天的单按系统算，HR 只能确认按系统。</summary>
    public static bool StatedChosen(CalculationInput input, DayTimeline t, LeaveRequest l)
        => input.StatedChosenLeaveIds?.Contains(l.Id) == true && l.Granularity == RequestGranularity.Hourly && !CoverageBuilder.SpansDays(t, l);

    /// <summary>企微统计时长折成分钟；单位为天时按当天工时折。</summary>
    public static int StatedMinutes(DayTimeline t, LeaveRequest l)
        => (int)Math.Round(l.StatedUnit == DurationUnit.Days ? l.StatedDuration * t.ScheduledMinutes : l.StatedDuration * 60);

    /// <summary>按时刻申请的请假，开始或结束时刻同时满足：严格落在当天班内、本地分钟不是 0 或 30、不在当天时间轴的任何分界上。
    /// 落在班外、休息里或分界上的时刻不影响计入的分钟，不算零碎；弹性班用已按到岗收窄的时间轴判。</summary>
    private static bool FragmentedEdge(CalculationInput input, DayTimeline t, LeaveRequest l)
    {
        if (l.Granularity != RequestGranularity.Hourly) return false;
        var inShift = BaseSet(t, deductLunch: true);
        var boundaries = new List<DateTime> { t.Nominal.Start, t.Nominal.End, t.HalfDayBoundaryUtc };
        boundaries.AddRange(t.Segments.SelectMany(s => new[] { s.Interval.Start, s.Interval.End }));
        boundaries.AddRange(t.RestSet.SelectMany(r => new[] { r.Start, r.End }));
        bool Fragmented(DateTime? edge) => edge.HasValue
            && inShift.Any(i => i.Start < edge && edge < i.End)
            && !boundaries.Contains(edge.Value)
            && TimeZoneInfo.ConvertTimeFromUtc(edge.Value, input.TenantTimeZone).Minute % 30 != 0;
        return Fragmented(l.StartUtc) || Fragmented(l.EndUtc);
    }

    /// <summary>原始时长扣掉被占用的时段；起步按申请本身（相连请假按整串）在班内的时长判断，否则被外出、出差或重叠旧单占掉一部分后，
    /// 剩下的零头会被抬回起步值而多算。<paramref name="roundAsChain"/> 为真时按整串时长取整，取整的零头记在这张上。
    /// 返回值里的 Rounded 是只取整、不起步的时长，起步抬出来的部分受当天空余时间限制，取整不受。</summary>
    private static (int Raw, int Effective, int Whole, int Rounded) Effective(DayTimeline t, DurationPolicy policy, IntervalSet own, IntervalSet occupied, IntervalSet? whole = null, bool roundAsChain = false)
    {
        var wholeMinutes = Cap(t, (whole ?? own).TotalMinutes);
        var raw = Cap(t, own.Subtract(occupied).TotalMinutes);
        if (!roundAsChain) return (raw, policy.Apply(raw, wholeMinutes - raw, t.IsFree ? t.ScheduledMinutes : 0), wholeMinutes, policy.Rounded(raw));
        // 向下取整的零头可能比这张本身还长，最少记 0
        var rounded = raw <= 0 ? 0 : Math.Max(0, raw + policy.Rounded(wholeMinutes) - wholeMinutes);
        return (raw, raw <= 0 ? 0 : Math.Max(rounded, policy.MinimumMinutes - (wholeMinutes - raw)), wholeMinutes, rounded);
    }

    /// <summary>起步抬出来的分钟从当天空闲的班内时间里扣，扣完为止；取整照旧。</summary>
    private static int WithinBudget(int rounded, int eff, ref int budget)
    {
        if (eff <= rounded) return eff;
        var take = Math.Min(eff - rounded, budget);
        budget -= take;
        return rounded + take;
    }

    // 没有配置口径就没有取整、起步与扣减规则：原样计入并留痕一次，供业务方发现后去配置
    private static DurationPolicy Resolve(DurationPolicy? policy, string kindName, List<WarningOutcome> warnings)
    {
        if (policy != null) return policy;
        if (!warnings.Any(w => w.Code == WarningCodes.PolicyMissing && w.Message == kindName))
            warnings.Add(new WarningOutcome(WarningCodes.PolicyMissing, kindName));
        return DurationPolicy.None;
    }

    /// <summary>按天计量的假起步要计到的班内时段：至少半天是碰到的半天，至少一天是整天；不按天、不起步或自由打卡班（由 <see cref="DurationPolicy.Apply"/> 按工时折半）为空。</summary>
    public static IntervalSet? DayUnitTarget(DayTimeline t, DurationPolicy policy, IntervalSet cover)
    {
        if (!policy.HalfDayUnit || t.IsFree || policy.MinimumHalfDays <= 0) return null;
        return policy.MinimumHalfDays >= 2 ? BaseSet(t, policy) : TouchedHalves(t, policy, cover);
    }

    /// <summary>申请碰到的半天（上午、下午按当天时间轴的半天分界切）在班内的部分。</summary>
    private static IntervalSet TouchedHalves(DayTimeline t, DurationPolicy policy, IntervalSet cover)
    {
        var basis = BaseSet(t, policy);
        return IntervalSet.From(new[] { t.Morning, t.Afternoon }
            .Select(half => basis.Intersect(IntervalSet.Of(half)))
            .Where(half => !half.Intersect(cover).IsEmpty)
            .SelectMany(half => half));
    }

    // 扣午休时从班段里减去配置的午休与班内休息段（段间空档本就不在班段里，减法为空）；不扣时弹性班按名义时段、固定班按班段。请假、外出、出差同一口径
    private static IntervalSet BaseSet(DayTimeline t, DurationPolicy policy) => BaseSet(t, policy.DeductLunch);

    public static IntervalSet BaseSet(DayTimeline t, bool deductLunch)
        => deductLunch ? t.SegmentSet.Subtract(t.RestSet) : (t.IsFlexible ? IntervalSet.Of(t.Nominal) : t.SegmentSet);

    // 一天最多按当天班次工时计：申请时段比班次长（跨午休、出差按自然日、外出到晚上）的部分是加班，走加班申请
    private static int Cap(DayTimeline t, int raw) => Math.Min(raw, t.ScheduledMinutes);

    // 自由打卡班没有班段，按自然日切出的半天是 12 小时；按天申请的半天就是半个标准工作日
    private static int FreeHalfDays(DayTimeline t, IntervalSet cover)
    {
        var half = t.ScheduledMinutes / 2;
        return (cover.Intersect(IntervalSet.Of(t.Morning)).IsEmpty ? 0 : half) + (cover.Intersect(IntervalSet.Of(t.Afternoon)).IsEmpty ? 0 : t.ScheduledMinutes - half);
    }

    private static void Warn(List<WarningOutcome> warnings, DayTimeline t, IntervalSet requestCover)
    {
        if (requestCover.Intersect(t.Nominal).IsEmpty) warnings.Add(new WarningOutcome(WarningCodes.RequestOutsideShift, "申请时段与班次无交集"));
    }

    // 自由打卡班没有上下班时刻：按时刻跨天的请假在首日从半途开始、末日到半途结束时，当天该截到几点无从得知，
    // 计入的分钟只是封顶到标准工作日的结果，留痕交 HR 人工核对；中间被整天覆盖的天没有歧义，不提示。
    // 当天有没有打卡都提示：没打卡只说明人没来，不说明这天该按整天还是半天请假计
    private static void WarnFreeShiftCrossDay(List<WarningOutcome> warnings, DayTimeline t, LeaveRequest l, IntervalSet cover)
    {
        if (!t.IsFree || l.Granularity != RequestGranularity.Hourly || !CoverageBuilder.SpansDays(t, l)) return;
        var inDay = cover.Intersect(t.Nominal).TotalMinutes;
        if (inDay == 0 || inDay >= t.Nominal.Minutes) return;
        if (warnings.All(w => w.Code != WarningCodes.FreeShiftCrossDayLeave))
            warnings.Add(new WarningOutcome(WarningCodes.FreeShiftCrossDayLeave, "自由打卡班的跨天请假，当天时长需人工核对"));
    }

    // 同类申请（同为外出/同为出差/同为请假）时段重叠：企微改单后旧单未撤时常见，重叠部分只按先进入的一条计入
    // 外出与出差时段重叠：同一段时间只能有一种是真的，重叠部分按出差计；留痕让 HR 去企微撤掉不对的那张。出差、外出期间请假是常态，不提示
    private static void WarnKindOverlap(List<WarningOutcome> warnings, IntervalSet requestCover, IntervalSet higherKinds, Guid requestId)
    {
        if (!requestCover.Intersect(higherKinds).IsEmpty) warnings.Add(new WarningOutcome(WarningCodes.RequestKindOverlap, requestId.ToString()));
    }

    private static void WarnOverlap(List<WarningOutcome> warnings, IntervalSet requestCover, IntervalSet accumulated, Guid requestId)
    {
        if (!requestCover.Intersect(accumulated).IsEmpty) warnings.Add(new WarningOutcome(WarningCodes.RequestOverlap, requestId.ToString()));
    }
}

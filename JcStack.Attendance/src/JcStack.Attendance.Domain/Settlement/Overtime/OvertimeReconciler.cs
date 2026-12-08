using System;
using JcStack.Attendance.Calculation;
using Volo.Abp;

namespace JcStack.Attendance.Settlement;

/// <summary>一天加班的核对结论。<paramref name="Confirmed"/> 为假即还等 HR 核对，<paramref name="EffectiveMinutes"/> 是暂记的数。</summary>
public readonly record struct OvertimeVerdict(bool Confirmed, OvertimeComparison Comparison, int EffectiveMinutes);

/// <summary>一天计入月报的加班怎么定。申请与系统一致、或文员表记的加班与系统一致（且不为 0）的天不用核对，直接按系统计；
/// 其余不一致与没申请的天要 HR 核对，核对前先记系统数（HR 的口径是三方取其一，没定之前系统数优先）；核对后按 HR 选的依据。</summary>
public static class OvertimeReconciler
{
    /// <param name="systemMinutes">系统按打卡算出的加班。</param>
    /// <param name="requestedMinutes">加班申请的时长；当天没有申请时为空。</param>
    /// <param name="basis">HR 的核对决定；没核对时为空。</param>
    /// <param name="manualMinutes">决定里记下的分钟（手填或文员），只在这两种依据时用。</param>
    /// <param name="clerkMinutes">一线文员表这天折出的加班；没有文员表或本组这天不统计加班时为空。</param>
    public static OvertimeVerdict Resolve(int systemMinutes, int? requestedMinutes, OvertimeDecisionBasis? basis, int? manualMinutes, int? clerkMinutes = null)
    {
        var comparison = requestedMinutes is not { } requested ? OvertimeComparison.Unrequested
            : requested == systemMinutes ? OvertimeComparison.Agreed : OvertimeComparison.Differs;
        return basis switch
        {
            OvertimeDecisionBasis.System => new OvertimeVerdict(true, comparison, systemMinutes),
            // 申请单之后被删掉的天，「以申请为准」已无所指，退回未核对
            OvertimeDecisionBasis.Application when requestedMinutes is { } applied => new OvertimeVerdict(true, comparison, applied),
            OvertimeDecisionBasis.Manual or OvertimeDecisionBasis.Clerk => new OvertimeVerdict(true, comparison, Check.NotNull(manualMinutes, nameof(manualMinutes)).Value),
            _ when comparison == OvertimeComparison.Agreed => new OvertimeVerdict(true, comparison, systemMinutes),
            // 文员与打卡两边独立记的一样多，已互为印证；按文员表的写法比到 0.1 小时（与一线逐日比对同一口径）。两边都是 0 不算，免得把有申请的天悄悄记成 0
            _ when systemMinutes > 0 && clerkMinutes is { } clerk && ClerkDayOverride.Round(clerk / 60m) == ClerkDayOverride.Round(systemMinutes / 60m)
                => new OvertimeVerdict(true, comparison, systemMinutes),
            _ => new OvertimeVerdict(false, comparison, systemMinutes)
        };
    }
}

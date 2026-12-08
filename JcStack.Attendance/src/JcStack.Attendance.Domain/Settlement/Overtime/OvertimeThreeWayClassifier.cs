using JcStack.Attendance.Calculation;

namespace JcStack.Attendance.Settlement;

/// <summary>
/// 加班三方的分类：指出两方一致时不同的那一方，HR 才能按「谁不同」成批处理。
/// 申请与系统按分钟比（同 <see cref="OvertimeReconciler"/> 的申请对比）；凡涉及文员表的比到 0.1 小时（同文员与打卡的对比）。
/// </summary>
public static class OvertimeThreeWayClassifier
{
    public static OvertimeThreeWay Classify(int? clerkMinutes, int? requestedMinutes, int systemMinutes)
    {
        if (requestedMinutes is not { } requested) return OvertimeThreeWay.Unrequested;
        var requestSystem = requested == systemMinutes;
        if (clerkMinutes is not { } clerk) return requestSystem ? OvertimeThreeWay.Agreed : OvertimeThreeWay.AllDiffer;
        var clerkRequest = SameHours(clerk, requested);
        var clerkSystem = SameHours(clerk, systemMinutes);
        return (clerkRequest, clerkSystem, requestSystem) switch
        {
            (true, true, true) => OvertimeThreeWay.Agreed,
            (_, true, false) => OvertimeThreeWay.RequestDiffers,
            (false, false, true) => OvertimeThreeWay.ClerkDiffers,
            (true, false, false) => OvertimeThreeWay.SystemDiffers,
            _ => OvertimeThreeWay.AllDiffer
        };
    }

    private static bool SameHours(int a, int b) => ClerkDayOverride.Round(a / 60m) == ClerkDayOverride.Round(b / 60m);
}

namespace JcStack.Attendance.Settlement;

/// <summary>加班三方（文员表、申请、打卡算出的系统数）怎么对不上。</summary>
public enum OvertimeThreeWay
{
    /// <summary>有申请，在场各方一样多。</summary>
    Agreed = 0,
    /// <summary>文员与系统一致，只有申请不同。</summary>
    RequestDiffers = 1,
    /// <summary>申请与系统一致，只有文员不同。</summary>
    ClerkDiffers = 2,
    /// <summary>文员与申请一致，只有系统不同。</summary>
    SystemDiffers = 3,
    /// <summary>没有两方一致的（含没有文员表、申请与系统又不同的天）。</summary>
    AllDiffer = 4,
    /// <summary>没有加班申请。</summary>
    Unrequested = 5
}

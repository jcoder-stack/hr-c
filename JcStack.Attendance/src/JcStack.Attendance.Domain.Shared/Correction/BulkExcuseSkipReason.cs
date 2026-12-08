namespace JcStack.Attendance.Correction;

/// <summary>确认了的一天导入时不豁免、但不算错误的原因：导出之后情况变了。</summary>
public enum BulkExcuseSkipReason
{
    /// <summary>这天已不旷工（如补了卡、补了假），或不在可豁免的日子里（今天及以后）。</summary>
    NoLongerAbsent = 0,
    /// <summary>这天已有确认无误、豁免判定、以文员为准或以系统为准（如别人先豁免了），不再列出。</summary>
    AlreadyConcluded = 1
}

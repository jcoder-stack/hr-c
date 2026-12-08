namespace JcStack.Attendance.Correction;

/// <summary>批量补卡导入时一个时间不补、但不算错误的原因：导出之后情况变了，补卡的目的已经达到。</summary>
public enum BulkMakeupSkipReason
{
    /// <summary>这一天已不需要补卡（已补齐、已确认或豁免等）。</summary>
    DayNotListed = 0,
    /// <summary>这张卡导出后已经有了。</summary>
    AlreadyPunched = 1,
    /// <summary>这张卡已不缺（如补了假勤）。</summary>
    NoLongerMissing = 2,
    /// <summary>这个人这一分钟已有卡。</summary>
    SameMinute = 3
}

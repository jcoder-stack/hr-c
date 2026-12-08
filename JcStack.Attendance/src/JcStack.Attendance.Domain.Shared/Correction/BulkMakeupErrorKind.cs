namespace JcStack.Attendance.Correction;

/// <summary>批量补卡文件里的错误；有任何一条整份不导入。</summary>
public enum BulkMakeupErrorKind
{
    UnknownAccount = 0,
    DuplicateRow = 1,
    InvalidDate = 2,
    DateOutOfPeriod = 3,
    PeriodClosed = 4,
    InvalidTime = 5,
    /// <summary>完整日期时间不是这一天或次日。</summary>
    TimeOutOfDay = 6,
    /// <summary>「已打 …」「不需要」的格子被改了。</summary>
    SystemCellChanged = 7,
    RemarkTooShort = 8,
    InvalidCountAsMakeup = 9,
    /// <summary>按条目提交时没写第几段，而这天有多段都可能是这张卡。</summary>
    AmbiguousSegment = 10,
    /// <summary>按条目提交时同一天同一张卡写了两次。</summary>
    DuplicateCard = 11
}

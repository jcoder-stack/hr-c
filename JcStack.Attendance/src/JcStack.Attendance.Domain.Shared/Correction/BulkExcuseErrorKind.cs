namespace JcStack.Attendance.Correction;

/// <summary>批量豁免旷工文件里的错误；有任何一条整份不导入。</summary>
public enum BulkExcuseErrorKind
{
    UnknownAccount = 0,
    DuplicateRow = 1,
    InvalidDate = 2,
    DateOutOfPeriod = 3,
    PeriodClosed = 4,
    /// <summary>「确认豁免」不是「是」也不是空。</summary>
    InvalidConfirm = 5,
    RemarkTooShort = 6
}

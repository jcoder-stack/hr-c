namespace JcStack.Attendance.Sync;

/// <summary>整周期同步被挡住的原因；None 表示可以同步。</summary>
public enum PeriodSyncBlock
{
    None = 0,
    /// <summary>企微连接或开始同步日期没有配置。</summary>
    NotConfigured = 1,
    /// <summary>周期已封账。</summary>
    PeriodClosed = 2,
    /// <summary>同步范围全部早于开始同步日期，这段数据归文件导入。</summary>
    BeforeSyncFrom = 3,
    /// <summary>周期还没开始。</summary>
    PeriodNotStarted = 4
}

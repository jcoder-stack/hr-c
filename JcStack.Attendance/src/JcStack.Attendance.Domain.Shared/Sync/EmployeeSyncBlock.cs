namespace JcStack.Attendance.Sync;

/// <summary>按人同步被挡住的原因；None 表示可以同步。</summary>
public enum EmployeeSyncBlock
{
    None = 0,
    /// <summary>企微连接或开始同步日期没有配置。</summary>
    NotConfigured = 1,
    /// <summary>员工没有绑定企微账号。</summary>
    NotBound = 2,
    /// <summary>离职日早于今天：账号已不在企微，只能导入文件。</summary>
    Left = 3,
    /// <summary>周期已封账。</summary>
    PeriodClosed = 4,
    /// <summary>同步范围全部早于开始同步日期，这段数据归文件导入。</summary>
    BeforeSyncFrom = 5,
    /// <summary>周期还没开始。</summary>
    PeriodNotStarted = 6
}

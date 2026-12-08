namespace JcStack.Attendance.Sync;

public enum SyncRunStatus
{
    Running = 0,
    Succeeded = 1,
    /// <summary>主体完成，但有若干条记录项需要人工处理。</summary>
    PartiallySucceeded = 2,
    Failed = 3,
    /// <summary>已受理、尚未开始的整周期同步，等后台逐个执行。</summary>
    Queued = 4
}

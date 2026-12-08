namespace JcStack.Attendance.Policy;

/// <summary>某年国家放假安排在缓存里的状态。只描述拿到的数据，取数失败与否另看最近一次失败原因。</summary>
public enum StatutoryArrangementState
{
    /// <summary>从没成功取到过（含只失败过）：不知道发没发布。</summary>
    NotFetched = 0,
    NotPublished = 1,
    /// <summary>已发布但缺放假日或缺调休上班日，自动填充不采用。</summary>
    Incomplete = 2,
    Complete = 3
}

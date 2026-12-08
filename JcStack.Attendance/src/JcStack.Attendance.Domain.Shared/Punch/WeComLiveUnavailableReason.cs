namespace JcStack.Attendance.Punch;

/// <summary>没能用企微实时查询结果的原因；None 表示没有问题（含不需要查询的情形）。</summary>
public enum WeComLiveUnavailableReason
{
    None = 0,
    NotConfigured = 1,
    ApiFailed = 2,
    NoData = 3
}

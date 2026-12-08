namespace JcStack.Attendance.Settlement;

/// <summary>一天的加班申请与系统按打卡算出的加班对比的结果。</summary>
public enum OvertimeComparison
{
    Agreed = 0,
    Differs = 1,
    /// <summary>系统算出了加班，但没有加班申请。</summary>
    Unrequested = 2
}

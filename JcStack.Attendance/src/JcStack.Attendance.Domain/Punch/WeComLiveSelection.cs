namespace JcStack.Attendance.Punch;

/// <summary>实时查询结果能不能用：接口两边都没有数据就退回文件原文。</summary>
public static class WeComLiveSelection
{
    public static WeComLiveUnavailableReason Decide(int reportCount, int punchCount)
        => reportCount == 0 && punchCount == 0 ? WeComLiveUnavailableReason.NoData : WeComLiveUnavailableReason.None;
}

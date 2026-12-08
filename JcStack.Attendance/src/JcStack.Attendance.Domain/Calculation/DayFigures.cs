namespace JcStack.Attendance.Calculation;

/// <summary>一天核算出的全部标量数字；既是 <see cref="DayResult"/> 的产出，也是 <see cref="AttendanceDay"/> 的存储形态。</summary>
/// <param name="OvertimeMinutes">当天取整、封顶后的加班分钟；所在组没开加班统计时为 0。</param>
public sealed record DayFigures(
    int TotalWorkMinutes,
    int LeaveMinutes,
    int OutingMinutes,
    int BusinessTripMinutes,
    int LateMinutes,
    int EarlyLeaveMinutes,
    int AbsentMinutes,
    int ScheduledMinutes,
    int PunchCount,
    AttendanceIssueFlags IssueFlags,
    int OvertimeMinutes = 0)
{
    public static readonly DayFigures Empty = new(0, 0, 0, 0, 0, 0, 0, 0, 0, AttendanceIssueFlags.None);
}

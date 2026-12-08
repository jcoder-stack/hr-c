namespace JcStack.Attendance.Calculation;

public static class DayFiguresMapper
{
    public static DayFiguresDto ToDto(DayFigures f) => new()
    {
        TotalWorkMinutes = f.TotalWorkMinutes, OvertimeMinutes = f.OvertimeMinutes, LeaveMinutes = f.LeaveMinutes, OutingMinutes = f.OutingMinutes, BusinessTripMinutes = f.BusinessTripMinutes,
        LateMinutes = f.LateMinutes, EarlyLeaveMinutes = f.EarlyLeaveMinutes, AbsentMinutes = f.AbsentMinutes, ScheduledMinutes = f.ScheduledMinutes,
        PunchCount = f.PunchCount, IssueFlags = f.IssueFlags
    };
}

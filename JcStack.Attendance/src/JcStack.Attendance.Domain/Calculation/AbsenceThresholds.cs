using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Calculation;

public sealed record AbsenceThresholds(int LateToleranceMinutes, int EarlyLeaveToleranceMinutes, int? LateGrace, int? LateStep, int? EarlyGrace, int? EarlyStep, bool GenerateIssues)
{
    // 组已被删除时没有可依据的判罚口径，按不折算处理：迟到早退照实记录，不折成旷工
    public static AbsenceThresholds From(AttendanceGroup? g, Shift shift) => g == null
        ? new(shift.LateToleranceMinutes, shift.EarlyLeaveToleranceMinutes, null, null, null, null, true)
        : new(shift.LateToleranceMinutes, shift.EarlyLeaveToleranceMinutes, g.LateAbsenceGraceMinutes, g.LateAbsenceStepMinutes, g.EarlyLeaveAbsenceGraceMinutes, g.EarlyLeaveAbsenceStepMinutes, g.GenerateIssues);
}

namespace JcStack.Attendance.Schedule;

/// <summary>排班异常的两类：没排班有打卡（休息日、节假日或没有排班行却打了卡）、班次与打卡不符（排的班与实际打卡对不上）。</summary>
public enum ScheduleAnomalyKind { OffSchedule = 0, ShiftMismatch = 1 }

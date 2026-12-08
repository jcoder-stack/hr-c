namespace JcStack.Attendance.Correction;

/// <summary>指定日期没有被列入「可确认」的原因。</summary>
public enum ConfirmSkipReason { NoIssue = 0, Corrected = 1, Confirmed = 2, OutsidePeriod = 3, ShiftMismatch = 4 }

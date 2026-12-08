namespace JcStack.Attendance.Correction;

/// <summary>纠正记录不能编辑也不能删除，只能作废。</summary>
public enum CorrectionStatus { Active = 0, Revoked = 1 }

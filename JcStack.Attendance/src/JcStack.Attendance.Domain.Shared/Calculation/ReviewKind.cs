namespace JcStack.Attendance.Calculation;

/// <summary>异常日的复核方式：Corrected 改过数字（含豁免），Confirmed 只确认无误；两者并存时算 Corrected。</summary>
public enum ReviewKind { None = 0, Corrected = 1, Confirmed = 2 }

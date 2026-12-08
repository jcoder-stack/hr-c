using System;

namespace JcStack.Attendance.Policy;

/// <summary>固定班班内的一段休息：不打卡、不计工时。时刻相对当日 00:00，可超 24 小时表示次日。</summary>
public sealed record ShiftRestBreak(TimeSpan Start, TimeSpan End);

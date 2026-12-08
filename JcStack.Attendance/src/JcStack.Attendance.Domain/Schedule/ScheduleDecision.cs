using System;

namespace JcStack.Attendance.Schedule;

/// <summary><paramref name="MatchedCheckInUtc"/> 是按打卡匹配时定下班次的那张上班卡，只供相邻日裁剪窗口使用，不落库。</summary>
public sealed record ScheduleDecision(DayKind Kind, Guid AttendanceGroupId, Guid? ShiftId, AssignmentSource AssignmentSource, ScheduleDecidedBy DecidedBy, DateTime WindowStartUtc, DateTime WindowEndUtc,
    DateTime? MatchedCheckInUtc = null);

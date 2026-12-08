using System;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Calculation;

/// <summary>异常分析用的一人一天：只取分析要的几个数，不加载整个日结果。</summary>
/// <param name="HasRequest">当天有请假、外出或出差时长。</param>
public sealed record IssueAnalysisDay(Guid EmployeeId, DateOnly Date, Guid? AttendanceGroupId, Guid? ShiftId, DayKind Kind, SettlementMode SettlementMode,
    AttendanceIssueFlags Flags, int LateMinutes, int EarlyLeaveMinutes, int AbsentMinutes, int PunchCount, bool HasRequest);

/// <summary>某人某天某一段缺了上班卡或下班卡。</summary>
public sealed record IssueMissingPunch(Guid EmployeeId, DateOnly Date, int SegmentIndex, AttendanceIssueFlags Flags);

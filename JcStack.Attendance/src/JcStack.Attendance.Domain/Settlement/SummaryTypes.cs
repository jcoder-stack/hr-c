using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

public sealed record LeaveTypeMinutes(LeaveType LeaveType, int Minutes, decimal Days);

/// <param name="GroupPatternKindsOfAdjustedDays">个人调过班的日子按考勤组规律本该是什么日；没开「应出勤按考勤组标准规律」时为空。</param>
/// <param name="ReviewedOvertimeMinutes">逐日计入的加班分钟（核对后的数）；为空时加班取日结果里系统算的数。</param>
/// <param name="NotEmployedDayKinds">周期内不在职的日子及其按本人考勤组规律各是什么日；没开「入离职当月应出勤按整月」时为空。</param>
public sealed record SummaryInput(IReadOnlyList<EmployeeDaySchedule> Schedules, IReadOnlyList<AttendanceDay> Days, int StandardWorkdayMinutes, AttendanceCreditRule Credit,
    IReadOnlyList<(DateOnly Date, DayKind Kind)> NotEmployedDayKinds, IReadOnlyDictionary<DateOnly, DayKind> GroupPatternKindsOfAdjustedDays,
    IReadOnlyDictionary<DateOnly, int>? ReviewedOvertimeMinutes = null);

public sealed record SummaryResult(SummaryFigures Figures, IReadOnlyList<LeaveTypeMinutes> LeaveByType)
{
    /// <summary>人工核算的行用它清零：数字全为零、假别为空。</summary>
    public static SummaryResult Empty { get; } = new(SummaryFigures.Empty, Array.Empty<LeaveTypeMinutes>());
}

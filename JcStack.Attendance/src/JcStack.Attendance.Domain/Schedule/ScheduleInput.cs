using System;
using System.Collections.Generic;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Schedule;

public sealed record ScheduleInput(
    Guid EmployeeId, DateOnly Date,
    IReadOnlyList<EmployeeAssignment> Assignments,
    Guid? DefaultGroupId,
    IReadOnlyList<ScheduleOverride> EmployeeOverrides,
    IReadOnlyList<ScheduleOverride> GroupOverrides,
    IReadOnlyDictionary<Guid, AttendanceGroup> Groups,
    IReadOnlyDictionary<Guid, Shift> Shifts,
    IReadOnlyDictionary<string, HolidayCalendar> Calendars,
    HolidayCalendar? DefaultCalendar,
    TimeZoneInfo TenantTimeZone, int WindowToleranceHours,
    MatchEvidence? MatchEvidence = null,
    ScheduleDecision? PreviousDay = null);

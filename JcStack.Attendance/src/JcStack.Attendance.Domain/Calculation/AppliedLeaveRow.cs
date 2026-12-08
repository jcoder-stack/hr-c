using System;

namespace JcStack.Attendance.Calculation;

/// <summary>某天核算采用的一张请假，带当天班次工时：假勤对比按单汇总系统与企微两边的时长。</summary>
public sealed record AppliedLeaveRow(Guid EmployeeId, DateOnly Date, Guid RequestId, int EffectiveMinutes, bool StatedPreferred, int? SystemMinutes, int ScheduledMinutes);

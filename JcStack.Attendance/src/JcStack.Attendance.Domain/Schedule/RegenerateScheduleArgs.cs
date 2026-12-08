using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Schedule;

/// <summary>EmployeeIds 为空表示区间内全员，由 ScheduleManager 按分配自行筛选目标。</summary>
public sealed record RegenerateScheduleArgs(Guid? TenantId, List<Guid>? EmployeeIds, DateOnly From, DateOnly To);

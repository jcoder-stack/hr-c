using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Schedule;

/// <summary>EmployeeIds 是目录同步中新建或换部门的员工；与 RegenerateScheduleArgs 不同，空名单没有「全员」含义，入队方须自行挡掉。</summary>
[Serializable]
public sealed record ReconcileAssignmentRulesArgs(Guid? TenantId, List<Guid> EmployeeIds);

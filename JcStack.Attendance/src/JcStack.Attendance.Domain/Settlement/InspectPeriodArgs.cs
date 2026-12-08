using System;

namespace JcStack.Attendance.Settlement;

[Serializable]
public sealed record InspectPeriodArgs(Guid? TenantId, string PeriodCode);

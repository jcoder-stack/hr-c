using System;

namespace JcStack.Attendance.Settlement;

[Serializable]
public sealed record SummarizePeriodArgs(Guid? TenantId, string PeriodCode);

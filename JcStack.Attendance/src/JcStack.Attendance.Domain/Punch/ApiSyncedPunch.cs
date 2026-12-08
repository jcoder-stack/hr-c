using System;

namespace JcStack.Attendance.Punch;

public sealed record ApiSyncedPunch(Guid Id, Guid EmployeeId, string ExternalRecordId, DateTime PunchTimeUtc);

using System;
using Volo.Abp.BackgroundJobs;

namespace JcStack.Attendance.Correction;

[BackgroundJobName("JcStack.Attendance.RecalculateAfterCorrection")]
public sealed record RecalculateAfterCorrectionArgs(Guid? TenantId, Guid EmployeeId, DateOnly From, DateOnly To);

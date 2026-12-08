using System;
using System.Collections.Generic;
using Volo.Abp.BackgroundJobs;

namespace JcStack.Attendance.Calculation;

[BackgroundJobName("JcStack.Attendance.RecalculateEmployees")]
public sealed record RecalculateEmployeesArgs(Guid? TenantId, Guid RunId, IReadOnlyList<Guid> EmployeeIds, DateOnly From, DateOnly To);

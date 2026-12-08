using System;
using System.Collections.Generic;
using Volo.Abp.BackgroundJobs;

namespace JcStack.Attendance.Schedule;

[BackgroundJobName("JcStack.Attendance.ApplyEmploymentChange")]
public sealed record ApplyEmploymentChangeArgs(Guid? TenantId, List<Guid> EmployeeIds, DateOnly From, DateOnly To);

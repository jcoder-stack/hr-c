using System;
using Volo.Abp.BackgroundJobs;

namespace JcStack.Attendance.Import;

[BackgroundJobName("JcStack.Attendance.AdvanceBulkImport")]
public sealed record AdvanceBulkImportArgs(Guid? TenantId, Guid TaskId);

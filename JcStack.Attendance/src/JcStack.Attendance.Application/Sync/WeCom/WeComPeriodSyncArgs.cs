using System;
using Volo.Abp.BackgroundJobs;

namespace JcStack.Attendance.Sync;

[BackgroundJobName("JcStack.Attendance.WeComPeriodSync")]
[Serializable]
/// <param name="ApprovalsOnly">只同步日子落在本周期的假勤，有变化才重算；定时同步已结束的上个月时为真，手动同步一律整周期。</param>
public sealed record WeComPeriodSyncArgs(Guid? TenantId, Guid RunId, string PeriodCode, bool ApprovalsOnly = false);

using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Import;

/// <summary>一个受影响的周期：要么记下本任务发起的重算 Run，要么记下跳过原因。核算进度不存这里，读取时按 Run 现查。</summary>
public class BulkImportTaskPeriod : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid BulkImportTaskId { get; private set; }
    public virtual string PeriodCode { get; private set; } = null!;
    public virtual DateOnly DateFrom { get; private set; }
    public virtual DateOnly DateTo { get; private set; }
    public virtual Guid? RunId { get; private set; }
    public virtual BulkImportPeriodSkip? Skip { get; private set; }
    public virtual string? ErrorCode { get; private set; }

    protected BulkImportTaskPeriod() { }

    internal BulkImportTaskPeriod(Guid id, Guid? tenantId, Guid taskId, string code, DateOnly from, DateOnly to, BulkImportPeriodSkip? skip) : base(id)
    {
        TenantId = tenantId; BulkImportTaskId = taskId; PeriodCode = code; DateFrom = from; DateTo = to; Skip = skip;
    }

    public virtual bool IsSettled => RunId != null || Skip != null;
    internal void SetRun(Guid runId) => RunId = runId;
    internal void SetSkip(BulkImportPeriodSkip skip, string? errorCode = null) { Skip = skip; ErrorCode = TextClip.Clip(errorCode, AttendanceConsts.MaxCodeLength); }
}

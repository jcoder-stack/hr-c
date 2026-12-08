using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Import;

/// <summary>一批导入里某一种跳过原因的条数。各原因之和恒等于 <see cref="ImportBatch.Skipped"/>。</summary>
public class ImportBatchSkip : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid ImportBatchId { get; private set; }
    public virtual ImportSkipReason Reason { get; private set; }
    public virtual int Count { get; private set; }

    protected ImportBatchSkip() { }

    public ImportBatchSkip(Guid id, Guid? tenantId, Guid importBatchId, ImportSkipReason reason, int count) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        ImportBatchId = importBatchId;
        Reason = reason;
        Count = Check.Range(count, nameof(count), 1, int.MaxValue);
    }

    /// <summary>调整条数；减到 0 时由所属批次移除本行。</summary>
    internal void Adjust(int delta)
        => Count = Check.Range(Count + delta, nameof(delta), 0, int.MaxValue);
}

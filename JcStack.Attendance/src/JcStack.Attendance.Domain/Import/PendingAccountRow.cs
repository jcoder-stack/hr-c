using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Import;

/// <summary>因账号还没绑定到员工而暂存的一行导入数据；账号绑定后据此重放，忽略或批次回滚后直接删除。</summary>
public class PendingAccountRow : CreationAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid ImportBatchId { get; private set; }
    public virtual ImportKind Kind { get; private set; }
    public virtual string Account { get; private set; } = null!;
    /// <summary>同一账号、同一 <see cref="Kind"/> 下的业务去重键：打卡按分钟、审批按外部编号，用于重导时识别同一行，与 RowNo 无关。</summary>
    public virtual string DedupeKey { get; private set; } = null!;
    /// <summary>行所属的业务日期；花名册、标签这类不按日的导入没有具体日期。</summary>
    public virtual DateOnly? DataDate { get; private set; }
    /// <summary>原始行的 JSON 快照，按 <see cref="Kind"/> 对应的导入器自行解析重放。</summary>
    public virtual string Payload { get; private set; } = null!;

    protected PendingAccountRow() { }

    public PendingAccountRow(Guid id, Guid? tenantId, Guid importBatchId, ImportKind kind, string account, string dedupeKey, DateOnly? dataDate, string payload) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        ImportBatchId = importBatchId;
        Kind = kind;
        Account = Check.NotNullOrWhiteSpace(account, nameof(account), AttendanceConsts.MaxCodeLength).Trim();
        DedupeKey = Check.NotNullOrWhiteSpace(dedupeKey, nameof(dedupeKey), AttendanceConsts.MaxDedupeKeyLength);
        DataDate = dataDate;
        Payload = Check.NotNullOrWhiteSpace(payload, nameof(payload));
    }

    /// <summary>审批状态在两次导出之间可能变化：同一去重键的行沿用原批次，只换成最新载荷与日期。</summary>
    public virtual void UpdatePayload(DateOnly? dataDate, string payload)
    {
        DataDate = dataDate;
        Payload = Check.NotNullOrWhiteSpace(payload, nameof(payload));
    }
}

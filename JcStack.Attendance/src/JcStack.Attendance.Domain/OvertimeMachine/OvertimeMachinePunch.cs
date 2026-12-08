using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>加班机的一张卡：自然日 + 当日分钟数。撤回批次时直接删除，所以不软删。</summary>
public class OvertimeMachinePunch : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid PersonId { get; private set; }
    public virtual DateOnly Date { get; private set; }
    public virtual int MinuteOfDay { get; private set; }
    public virtual Guid ImportBatchId { get; private set; }

    protected OvertimeMachinePunch() { }

    public OvertimeMachinePunch(Guid id, Guid? tenantId, Guid personId, DateOnly date, int minuteOfDay, Guid importBatchId) : base(id)
    {
        TenantId = tenantId;
        PersonId = personId;
        Date = date;
        MinuteOfDay = Check.Range(minuteOfDay, nameof(minuteOfDay), 0, 24 * 60 - 1);
        ImportBatchId = importBatchId;
    }
}

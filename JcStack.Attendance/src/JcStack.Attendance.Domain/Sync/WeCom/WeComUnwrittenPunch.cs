using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Sync;

/// <summary>企微日报没有该日记录、因而未写入打卡的企微卡；仅供查看，不参与核算。</summary>
public class WeComUnwrittenPunch : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }

    /// <summary>归属日（夜班归前一天）。</summary>
    public virtual DateOnly Date { get; private set; }

    public virtual DateTime PunchTimeUtc { get; private set; }
    public virtual Guid SyncRunId { get; private set; }

    protected WeComUnwrittenPunch() { }

    public WeComUnwrittenPunch(Guid id, Guid? tenantId, Guid employeeId, DateOnly date, DateTime punchTimeUtc, Guid syncRunId) : base(id)
    {
        TenantId = tenantId;
        EmployeeId = employeeId;
        Date = date;
        PunchTimeUtc = punchTimeUtc;
        SyncRunId = syncRunId;
    }
}

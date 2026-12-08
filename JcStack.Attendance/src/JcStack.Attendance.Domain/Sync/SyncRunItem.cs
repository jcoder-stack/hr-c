using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;
using JcStack.Attendance.Import;

namespace JcStack.Attendance.Sync;

/// <summary>同步中需要留痕给 HR 的一条情形；只存定位用的标识与结论，不存 OA 返回的其余个人信息。</summary>
public class SyncRunItem : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid SyncRunId { get; private set; }
    public virtual SyncRunItemType Type { get; private set; }
    public virtual string? OaPersonId { get; private set; }
    public virtual string? JobNum { get; private set; }
    public virtual string? WeComAccount { get; private set; }
    /// <summary>外部系统里这一项的键（如企微审批单号），用来让同一个键只记一次。</summary>
    public virtual string? ExternalKey { get; private set; }
    public virtual string Message { get; private set; } = null!;
    public virtual Guid? EmployeeId { get; private set; }

    protected SyncRunItem() { }

    public SyncRunItem(Guid id, Guid? tenantId, Guid syncRunId, SyncRunItemDraft draft) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        SyncRunId = syncRunId;
        Type = draft.Type;
        OaPersonId = TextClip.Clip(draft.OaPersonId, AttendanceConsts.MaxCodeLength);
        JobNum = TextClip.Clip(draft.JobNum, AttendanceConsts.MaxCodeLength);
        WeComAccount = TextClip.Clip(draft.WeComAccount, AttendanceConsts.MaxCodeLength);
        ExternalKey = TextClip.Clip(draft.ExternalKey, AttendanceConsts.MaxCodeLength);
        EmployeeId = draft.EmployeeId;
        Message = TextClip.Clip(draft.Message, AttendanceConsts.MaxRemarkLength) ?? string.Empty;
    }
}

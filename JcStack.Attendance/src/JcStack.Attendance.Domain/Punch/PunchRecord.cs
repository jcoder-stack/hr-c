using System;
using JcStack.Attendance.Request;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Punch;

public class PunchRecord : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual DateTime PunchTimeUtc { get; private set; }
    public virtual PunchSource Source { get; private set; }
    public virtual PunchKind Kind { get; private set; }
    /// <summary>企微打卡无稳定 Id，用「账号|本地 yyyy-MM-dd HH:mm」；补卡生成的打卡用审批编号。</summary>
    public virtual string ExternalRecordId { get; private set; } = null!;
    public virtual Guid? ImportBatchId { get; private set; }
    /// <summary>非空表示这是 HR 人工补的卡；导入回滚只按 ImportBatchId 删，碰不到它。</summary>
    public virtual Guid? CorrectionId { get; private set; }
    public virtual string? Remark { get; private set; }
    /// <summary>企微「打卡类型」对应的上下班；外出打卡、补卡生成与 HR 人工补的卡为空。</summary>
    public virtual PunchType? WeComSide { get; private set; }
    /// <summary>企微「打卡状态」里的失效 / 管理员校准标记；核算据此让校准卡取代同一侧的失效卡。</summary>
    public virtual WeComPunchMark WeComMark { get; private set; }
    /// <summary>这张卡由企微接口同步写入、由同步按接口结果增删改；文件导入与人工的卡同步不动。</summary>
    public virtual bool IsApiSynced { get; private set; }

    protected PunchRecord() { }

    public PunchRecord(Guid id, Guid? tenantId, Guid employeeId, DateTime punchTimeUtc, PunchSource source, PunchKind kind, string externalRecordId, Guid? importBatchId, string? remark) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        EmployeeId = employeeId;
        PunchTimeUtc = punchTimeUtc;
        Source = source;
        ExternalRecordId = Check.NotNullOrWhiteSpace(externalRecordId, nameof(externalRecordId), AttendanceConsts.MaxExternalRecordIdLength);
        ImportBatchId = importBatchId;
        Update(kind, remark);
    }

    public virtual PunchRecord MarkApiSynced()
    {
        IsApiSynced = true;
        return this;
    }

    /// <summary>文件里也有这张卡：归这份文件，回滚文件时随之删除，下次同步再写回；之后同步不再动它。</summary>
    public virtual PunchRecord AdoptFromFile(Guid importBatchId)
    {
        IsApiSynced = false;
        ImportBatchId = importBatchId;
        return this;
    }

    public virtual void LinkCorrection(Guid? correctionId) => CorrectionId = correctionId;

    public virtual PunchRecord Update(PunchKind kind, string? remark)
    {
        Kind = kind;
        Remark = Check.Length(remark, nameof(remark), AttendanceConsts.MaxRemarkLength);
        return this;
    }

    public virtual PunchRecord SetWeComMarks(PunchType? side, WeComPunchMark mark)
    {
        WeComSide = side;
        WeComMark = mark;
        return this;
    }
}

using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Settlement;

/// <summary>上传给对账的表读出的内容（不是原文件）。企微月报一租户一周期一行，重新上传整体覆盖；
/// 一线文员表一个导入批次一行，同名文件以最近一次没回滚的为准（<see cref="FrontlineReconcile.FrontlineSheetFiles"/>）。
/// 打开对账页时拿它与系统当前的数字现比，纠正、重算之后不用重新上传。内容里有员工姓名。</summary>
public class ReconcileSnapshot : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string PeriodCode { get; private set; } = default!;
    public virtual ReconcileSnapshotKind Kind { get; private set; }
    /// <summary>上传的文件名，顿号分隔，只供页面显示。</summary>
    public virtual string FileNames { get; private set; } = "";
    /// <summary>读出的表内容，JSON；格式由 <see cref="Kind"/> 对应的序列化器定。</summary>
    public virtual string Payload { get; private set; } = "";
    public virtual DateTime SavedAtUtc { get; private set; }
    public virtual Guid? SavedBy { get; private set; }
    /// <summary>从数据源导入来的文员表所属的导入批次；回滚批次即删掉这一行。对账页整体上传的旧内容与企微月报为空。</summary>
    public virtual Guid? ImportBatchId { get; private set; }

    protected ReconcileSnapshot() { }

    public ReconcileSnapshot(Guid id, Guid? tenantId, string periodCode, ReconcileSnapshotKind kind, Guid? importBatchId = null) : base(id)
    {
        ImportBatchId = importBatchId;
        TenantId = tenantId;
        PeriodCode = Check.NotNullOrWhiteSpace(periodCode, nameof(periodCode), AttendanceConsts.PeriodCodeLength);
        Kind = kind;
    }

    public virtual void Replace(string fileNames, string payload, DateTime nowUtc, Guid? userId)
    {
        FileNames = Check.Length(fileNames, nameof(fileNames), AttendanceConsts.MaxReconcileFileNamesLength) ?? "";
        Payload = Check.NotNullOrEmpty(payload, nameof(payload));
        SavedAtUtc = nowUtc;
        SavedBy = userId;
    }
}

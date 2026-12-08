using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Import;

public class ImportBatch : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual ImportKind Kind { get; private set; }
    public virtual string FileName { get; private set; } = null!;
    public virtual bool DryRun { get; private set; }
    public virtual ImportBatchStatus Status { get; private set; }
    /// <summary>文件内数据的本地日期极值，由行推出。</summary>
    public virtual DateOnly? DataFrom { get; private set; }
    public virtual DateOnly? DataTo { get; private set; }
    public virtual int TotalRows { get; private set; }
    public virtual int Created { get; private set; }
    public virtual int Updated { get; private set; }
    public virtual int Revoked { get; private set; }
    public virtual int Skipped { get; private set; }
    public virtual int Failed { get; private set; }
    public virtual string? FailureMessage { get; private set; }
    public virtual ImportBatchOrigin Origin { get; private set; }
    /// <summary>接口同步产生的批次所属的同步运行；上传批次为空。</summary>
    public virtual Guid? SyncRunId { get; private set; }
    /// <summary>按人同步产生的批次所属的员工；文件上传和整体同步的批次为空。</summary>
    public virtual Guid? EmployeeId { get; private set; }
    /// <summary>只保存 Failed / Revoked / Warning 行。</summary>
    public virtual ICollection<ImportBatchRow> Rows { get; protected set; } = null!;
    /// <summary>跳过的原因与条数。逐行落库「这个槽位没有卡」是噪音，但只给一个跳过数又说不清该不该担心。</summary>
    public virtual ICollection<ImportBatchSkip> Skips { get; protected set; } = null!;

    protected ImportBatch() { }

    public ImportBatch(Guid id, Guid? tenantId, ImportKind kind, string fileName, bool dryRun,
        ImportBatchOrigin origin = ImportBatchOrigin.Upload, Guid? syncRunId = null, Guid? employeeId = null) : base(id)
    {
        Origin = origin;
        SyncRunId = syncRunId;
        EmployeeId = employeeId;
        TenantId = tenantId ?? TenantId;
        Kind = kind;
        FileName = Check.NotNullOrWhiteSpace(fileName, nameof(fileName), AttendanceConsts.MaxFileNameLength);
        DryRun = dryRun;
        Status = ImportBatchStatus.Imported;
        Rows = new List<ImportBatchRow>();
        Skips = new List<ImportBatchSkip>();
    }

    /// <summary>花名册与离职批次是就地更新员工档案，没有「本批创建的记录」可删，因此永不可回滚；
    /// 接口同步的批次回滚了，下一次同步又会把同样的数据拉回来，同样不可回滚。</summary>
    public virtual bool CanRollback => Status == ImportBatchStatus.Imported && !DryRun && !Kind.IsDirectorySource() && Origin == ImportBatchOrigin.Upload;

    public virtual ImportBatch AddRow(Guid rowId, int rowNo, ImportRowOutcome outcome, string? externalRecordId, string? employeeExternalId, string message)
    {
        Rows.Add(new ImportBatchRow(rowId, TenantId, Id, rowNo, outcome, externalRecordId, employeeExternalId, message));
        return this;
    }

    public virtual ImportBatch AddSkip(Guid skipId, ImportSkipReason reason, int count)
    {
        Skips.Add(new ImportBatchSkip(skipId, TenantId, Id, reason, count));
        return this;
    }

    public virtual ImportBatch Complete(int total, int created, int updated, int revoked, int skipped, int failed, DateOnly? dataFrom, DateOnly? dataTo)
    {
        TotalRows = total; Created = created; Updated = updated; Revoked = revoked; Skipped = skipped; Failed = failed;
        DataFrom = dataFrom; DataTo = dataTo;
        Status = ImportBatchStatus.Imported;
        return this;
    }

    /// <summary>
    /// 暂存行绑定后补入本批：写入的行从「未绑定」跳过里转成新建 / 更新 / 失败，跳过总数随之减少。
    /// 扣减以现存的未绑定条数为上限：补入是绑定的附带动作，计数对不上不该让绑定失败。
    /// </summary>
    public virtual ImportBatch RecordReplay(int created, int updated, int skippedNotBound, int failed = 0)
    {
        Check.Range(created, nameof(created), 0, int.MaxValue);
        Check.Range(updated, nameof(updated), 0, int.MaxValue);
        Check.Range(failed, nameof(failed), 0, int.MaxValue);
        Check.Range(skippedNotBound, nameof(skippedNotBound), 0, int.MaxValue);
        Created += created; Updated += updated; Failed += failed;
        Skipped -= TakeNotBound(skippedNotBound);
        return this;
    }

    /// <summary>补入时仍被跳过的行（如所属周期已封账）：跳过总数不变，只把原因从「未绑定」改成真实原因。</summary>
    public virtual ImportBatch ReclassifyNotBoundSkips(Guid skipId, ImportSkipReason reason, int count)
    {
        Check.Range(count, nameof(count), 0, int.MaxValue);
        var moved = TakeNotBound(count);
        if (moved == 0) return this;
        var target = Skips.FirstOrDefault(s => s.Reason == reason);
        if (target == null) AddSkip(skipId, reason, moved);
        else target.Adjust(moved);
        return this;
    }

    private int TakeNotBound(int count)
    {
        var skip = Skips.FirstOrDefault(s => s.Reason == ImportSkipReason.AccountNotBound);
        if (skip == null || count == 0) return 0;
        var taken = Math.Min(count, skip.Count);
        skip.Adjust(-taken);
        if (skip.Count == 0) Skips.Remove(skip);
        return taken;
    }

    public virtual ImportBatch MarkFailed(string message)
    {
        Status = ImportBatchStatus.Failed;
        FailureMessage = message.Length > AttendanceConsts.MaxFailureMessageLength ? message[..AttendanceConsts.MaxFailureMessageLength] : message;
        return this;
    }

    public virtual ImportBatch MarkRolledBack()
    {
        if (!CanRollback) throw new BusinessException(AttendanceErrorCodes.ImportBatchNotRollbackable).WithData("Status", Status).WithData("DryRun", DryRun);
        Status = ImportBatchStatus.RolledBack;
        return this;
    }
}

using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Import;

public sealed record ItemPreview(int TotalRows, DateOnly? DataFrom, DateOnly? DataTo, int ParseErrorCount, DateTime? LatestCompletedLocal, DateOnly? DominantMonth);

/// <summary>一个导入项：文件里命中的一种导入。正式导入时成为一个独立批次。</summary>
public class BulkImportTaskItem : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid BulkImportTaskId { get; private set; }
    public virtual Guid FileId { get; private set; }
    public virtual int PartIndex { get; private set; }
    public virtual ImportKind Kind { get; private set; }
    public virtual string Sheet { get; private set; } = null!;
    public virtual string? AuxiliarySheets { get; private set; }
    public virtual string? Warning { get; private set; }
    public virtual int ExecutionOrder { get; private set; }
    public virtual bool Excluded { get; private set; }
    public virtual bool Previewed { get; private set; }
    public virtual string? PreviewFailure { get; private set; }
    public virtual int TotalRows { get; private set; }
    public virtual DateOnly? DataFrom { get; private set; }
    public virtual DateOnly? DataTo { get; private set; }
    public virtual int ParseErrorCount { get; private set; }
    public virtual DateTime? LatestCompletedLocal { get; private set; }
    public virtual DateOnly? DominantMonth { get; private set; }
    public virtual Guid? PreviewBatchId { get; private set; }
    public virtual string? RosterPreviewFailure { get; private set; }
    public virtual Guid? BatchId { get; private set; }
    public virtual BulkImportItemOutcome Outcome { get; private set; }
    public virtual string? FailureMessage { get; private set; }

    protected BulkImportTaskItem() { }

    internal BulkImportTaskItem(Guid id, Guid? tenantId, Guid taskId, Guid fileId, int partIndex, ImportKind kind, string sheet, string? auxiliarySheets, string? warning) : base(id)
    {
        TenantId = tenantId; BulkImportTaskId = taskId; FileId = fileId; PartIndex = partIndex; Kind = kind;
        Sheet = sheet; AuxiliarySheets = auxiliarySheets; Warning = TextClip.Clip(warning, AttendanceConsts.MaxImportMessageLength);
        Outcome = BulkImportItemOutcome.Pending;
    }

    internal void SetExecutionOrder(int order) => ExecutionOrder = order;
    internal void SetExcluded(bool excluded) => Excluded = excluded;

    internal void RecordPreview(ItemPreview p)
    {
        Previewed = true; PreviewFailure = null;
        TotalRows = p.TotalRows; DataFrom = p.DataFrom; DataTo = p.DataTo; ParseErrorCount = p.ParseErrorCount;
        LatestCompletedLocal = p.LatestCompletedLocal; DominantMonth = p.DominantMonth;
    }

    internal void ResetPreview() { Previewed = false; PreviewFailure = null; }

    internal void RecordPreviewFailure(string reason) { Previewed = true; PreviewFailure = TextClip.Clip(reason, AttendanceConsts.MaxFailureMessageLength); }

    internal void RecordRosterPreview(Guid? batchId, string? failure) { PreviewBatchId = batchId; RosterPreviewFailure = TextClip.Clip(failure, AttendanceConsts.MaxFailureMessageLength); }

    internal void ResetRosterPreview() { PreviewBatchId = null; RosterPreviewFailure = null; }

    internal void ChangeRosterMonth(DateOnly? month)
    {
        if (!Previewed || PreviewFailure != null) return;
        (DataFrom, DataTo) = RosterRange(month);
    }

    /// <summary>花名册行里没有日期，数据区间按所属月份整月算；没填月份就没有区间。</summary>
    public static (DateOnly? From, DateOnly? To) RosterRange(DateOnly? month)
        => month is { } m ? (new DateOnly(m.Year, m.Month, 1), new DateOnly(m.Year, m.Month, 1).AddMonths(1).AddDays(-1)) : (null, null);

    internal Guid Begin(Guid batchId) => BatchId ??= batchId;

    internal void Complete() => Outcome = BulkImportItemOutcome.Imported;

    internal void Fail(string message) { Outcome = BulkImportItemOutcome.Failed; FailureMessage = TextClip.Clip(message, AttendanceConsts.MaxFailureMessageLength); }

    internal void MarkNotRun() => Outcome = BulkImportItemOutcome.NotRunStopped;

    internal void MarkExcludedOutcome() => Outcome = BulkImportItemOutcome.Excluded;
}

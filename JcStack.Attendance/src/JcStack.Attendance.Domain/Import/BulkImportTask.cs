using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using JcStack.Attendance.Import.Formats;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Import;

/// <summary>
/// 一次批量导入：HR 一次交来的一组文件，识别、预览、确认后逐项导入，导完对受影响的未封账周期整期重算。
/// 每个导入项仍是独立批次，回滚规则不变；本聚合只把它们归在一起并记下执行到哪一步。
/// </summary>
public class BulkImportTask : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual BulkImportStatus Status { get; private set; }
    public virtual BulkImportSource Source { get; private set; }
    /// <summary>HR 花名册所属月份，取该月 1 日。</summary>
    public virtual DateOnly? Month { get; private set; }
    /// <summary>导完要重算的周期编码（yyyy-MM），由 HR 勾选；空表示只导入、不核算。</summary>
    public virtual IReadOnlyList<string> RecalculatePeriods { get; private set; } = Array.Empty<string>();
    public virtual bool StartImmediately { get; private set; }
    public virtual string? StopReason { get; private set; }
    public virtual bool WaitTimedOut { get; private set; }
    /// <summary>导入全部结束的时刻。</summary>
    public virtual DateTime? ImportsFinishedAtUtc { get; private set; }
    /// <summary>开始等待后台作业、或开始发起重算的时刻，用来判断有没有等过头。</summary>
    public virtual DateTime? WaitingSinceUtc { get; private set; }
    public virtual ICollection<BulkImportTaskFile> Files { get; protected set; } = null!;
    public virtual ICollection<BulkImportTaskItem> Items { get; protected set; } = null!;
    public virtual ICollection<BulkImportTaskIssue> Issues { get; protected set; } = null!;
    public virtual ICollection<BulkImportTaskPeriod> Periods { get; protected set; } = null!;

    protected BulkImportTask() { }

    public BulkImportTask(Guid id, Guid? tenantId, BulkImportSource source, DateOnly? month, IEnumerable<string> recalculatePeriods, bool startImmediately) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        Source = source;
        Month = FirstOfMonth(month);
        RecalculatePeriods = NormalizePeriods(recalculatePeriods);
        StartImmediately = startImmediately;
        Status = BulkImportStatus.Previewing;
        Files = new List<BulkImportTaskFile>();
        Items = new List<BulkImportTaskItem>();
        Issues = new List<BulkImportTaskIssue>();
        Periods = new List<BulkImportTaskPeriod>();
    }

    public virtual bool IsTerminal => Status is BulkImportStatus.Completed or BulkImportStatus.Stopped or BulkImportStatus.Discarded;

    public virtual bool HasFileFailure => Items.Any(i => i.Outcome == BulkImportItemOutcome.Failed);

    public virtual BulkImportTaskFile AddFile(Guid fileId, string fileName, string contentHash, long length, string? blobName)
    {
        EnsureStatus(BulkImportStatus.Previewing);
        var file = new BulkImportTaskFile(fileId, TenantId, Id, Files.Count, fileName, contentHash, length, blobName);
        Files.Add(file);
        return file;
    }

    public virtual void MarkFile(Guid fileId, FileRecognition recognition, string message)
        => GetFile(fileId).SetRecognition(recognition, null, null, message);

    public virtual void Recognize(Guid fileId, FileClassification classification, IReadOnlyList<Guid> itemIds)
    {
        EnsureStatus(BulkImportStatus.Previewing);
        if (itemIds.Count != classification.Parts.Count) throw new ArgumentException("导入项 Id 个数与识别出的种类数不一致", nameof(itemIds));
        GetFile(fileId).SetRecognition(classification.Recognition, string.Join("、", classification.SheetNames),
            classification.UnusedSheets.Count > 0 ? string.Join("、", classification.UnusedSheets) : null, classification.Message);
        for (var i = 0; i < classification.Parts.Count; i++)
        {
            var p = classification.Parts[i];
            Items.Add(new BulkImportTaskItem(itemIds[i], TenantId, Id, fileId, i, p.Kind, p.Sheet,
                p.AuxiliarySheets.Count > 0 ? string.Join("、", p.AuxiliarySheets) : null, p.Warning));
        }
    }

    public virtual void RecordItemPreview(Guid itemId, ItemPreview preview) => GetItem(itemId).RecordPreview(preview);

    public virtual void RecordItemPreviewFailure(Guid itemId, string reason) => GetItem(itemId).RecordPreviewFailure(reason);

    public virtual void AddIssue(Guid issueId, Guid itemId, BulkImportIssueKind kind, int? rowNo, string? externalRecordId, string? account, string message, int count)
        => Issues.Add(new BulkImportTaskIssue(issueId, TenantId, Id, GetItem(itemId).Id, kind, rowNo, externalRecordId, account, message, count));

    /// <summary>花名册试运行整份失败也算预览失败：试运行批次可能没建出来（流水线抛出），所以批次 Id 可空。</summary>
    public virtual void RecordRosterPreview(Guid itemId, Guid? previewBatchId, string? failure) => GetItem(itemId).RecordRosterPreview(previewBatchId, failure);

    /// <summary>还要跑试运行的排班表项：排班表与已有手工分配重叠的行要到正式导入才失败，预览时先试运行，让 HR 事先看到。
    /// 试运行不阻止导入，结果和花名册试运行记在同一组字段上。</summary>
    public virtual IEnumerable<BulkImportTaskItem> ItemsAwaitingScheduleTrial()
        => ActiveItems().Where(i => i.Kind == ImportKind.Schedule && i.Previewed && i.PreviewFailure == null && i.PreviewBatchId == null && i.RosterPreviewFailure == null);

    /// <summary>还要跑试运行的花名册项：只在恰好一份、填了月份、解析成功时才跑，多份或缺月份已是阻止项，跑了也白跑。</summary>
    public virtual IEnumerable<BulkImportTaskItem> ItemsAwaitingRosterPreview()
    {
        var rosters = ActiveItems().Where(i => i.Kind == ImportKind.HrRoster).ToList();
        if (rosters.Count != 1 || Month == null) return Array.Empty<BulkImportTaskItem>();
        return rosters.Where(i => i.Previewed && i.PreviewFailure == null && i.PreviewBatchId == null && i.RosterPreviewFailure == null);
    }

    public virtual void AssignExecutionOrder()
    {
        var uploadIndex = Files.ToDictionary(f => f.Id, f => f.UploadIndex);
        var ordered = Items
            .OrderBy(i => i.Kind.BulkOrder())
            // 同种类审批按导出新旧：完成时间为空的行会盖掉库里已通过的状态，旧导出必须先导
            .ThenBy(i => i.Kind.IsApproval() ? i.LatestCompletedLocal ?? DateTime.MinValue : DateTime.MinValue)
            .ThenBy(i => uploadIndex[i.FileId])
            .ThenBy(i => i.PartIndex)
            .ToList();
        for (var n = 0; n < ordered.Count; n++) ordered[n].SetExecutionOrder(n + 1);
    }

    public virtual IReadOnlyList<BulkImportBlocker> GetBlockers(bool rosterEverImported)
    {
        var active = ActiveItems().ToList();
        var rosters = active.Where(i => i.Kind == ImportKind.HrRoster).ToList();
        var blockers = new List<BulkImportBlocker>();
        if (active.Count == 0) blockers.Add(BulkImportBlocker.NothingToImport);
        if (rosters.Count > 1) blockers.Add(BulkImportBlocker.MultipleRosters);
        if (rosters.Count > 0 && Month == null) blockers.Add(BulkImportBlocker.MonthMissing);
        if (rosters.Any(r => r.PreviewFailure != null || r.RosterPreviewFailure != null)) blockers.Add(BulkImportBlocker.RosterPreviewFailed);
        if (active.Count > 0 && rosters.Count == 0 && !rosterEverImported) blockers.Add(BulkImportBlocker.RosterNeverImported);
        return blockers;
    }

    public virtual void CompletePreview(IReadOnlyCollection<BulkImportBlocker> blockers)
    {
        EnsureStatus(BulkImportStatus.Previewing);
        Status = StartImmediately && blockers.Count == 0 ? BulkImportStatus.Importing : BulkImportStatus.AwaitingConfirmation;
    }

    public virtual bool ChangeOptions(DateOnly? month, IEnumerable<string> recalculatePeriods)
    {
        EnsureStatus(BulkImportStatus.AwaitingConfirmation);
        RecalculatePeriods = NormalizePeriods(recalculatePeriods);
        var normalized = FirstOfMonth(month);
        if (normalized == Month) return false;
        Month = normalized;
        // 花名册的数据区间就是所属月份，换了月份预估的周期也要跟着换；文件本身不用重新解析
        foreach (var roster in Items.Where(i => i.Kind == ImportKind.HrRoster)) { roster.ResetRosterPreview(); roster.ChangeRosterMonth(normalized); }
        // 文员表按月份取表，试运行的结论跟着月份变
        foreach (var sheet in Items.Where(i => i.Kind == ImportKind.FrontlineSheet)) sheet.ResetPreview();
        Status = BulkImportStatus.Previewing;
        return true;
    }

    public virtual bool SetExcluded(Guid itemId, bool excluded)
    {
        EnsureStatus(BulkImportStatus.AwaitingConfirmation);
        var item = GetItem(itemId);
        if (item.Excluded == excluded) return false;
        item.SetExcluded(excluded);
        if (item.Kind != ImportKind.HrRoster) return false;
        // 花名册项进出会改变「恰好一份」的判断，试运行结果要重跑
        foreach (var roster in Items.Where(i => i.Kind == ImportKind.HrRoster)) roster.ResetRosterPreview();
        Status = BulkImportStatus.Previewing;
        return true;
    }

    public virtual void Start(IReadOnlyCollection<BulkImportBlocker> blockers)
    {
        EnsureStatus(BulkImportStatus.AwaitingConfirmation);
        if (blockers.Count > 0)
            throw new BusinessException(AttendanceErrorCodes.BulkImportBlocked).WithData("Reasons", string.Join("；", blockers.Select(BulkImportBlockerText.Of)));
        Status = BulkImportStatus.Importing;
    }

    /// <summary>导入中不能放弃，免得留下导了一半的状态；导完之后放弃只是不再自动发起重算，已导入的数据不动。</summary>
    public virtual void Discard()
    {
        EnsureStatus(BulkImportStatus.Previewing, BulkImportStatus.AwaitingConfirmation, BulkImportStatus.WaitingForJobs, BulkImportStatus.Recalculating);
        Status = BulkImportStatus.Discarded;
    }

    public virtual BulkImportTaskItem? NextItem()
        => Status != BulkImportStatus.Importing ? null
            : ActiveItems().Where(i => i.Outcome == BulkImportItemOutcome.Pending).OrderBy(i => i.ExecutionOrder).FirstOrDefault();

    public virtual Guid BeginItem(Guid itemId, Guid batchId)
    {
        EnsureStatus(BulkImportStatus.Importing);
        return GetItem(itemId).Begin(batchId);
    }

    public virtual void CompleteItem(Guid itemId)
    {
        EnsureStatus(BulkImportStatus.Importing);
        GetItem(itemId).Complete();
    }

    public virtual void FailItem(Guid itemId, string message)
    {
        EnsureStatus(BulkImportStatus.Importing);
        var item = GetItem(itemId);
        item.Fail(message);
        if (item.Kind != ImportKind.HrRoster) return;
        // 后面的文件按姓名绑定账号要靠这份花名册，它没生效就不能接着导
        foreach (var rest in ActiveItems().Where(i => i.Outcome == BulkImportItemOutcome.Pending)) rest.MarkNotRun();
        StopReason = TextClip.Clip($"HR 花名册导入失败：{message}", AttendanceConsts.MaxFailureMessageLength);
        Status = BulkImportStatus.Stopped;
    }

    public virtual void FinishImports(DateTime nowUtc, IReadOnlyList<PlannedPeriod> periods, IReadOnlyList<Guid> periodIds)
    {
        EnsureStatus(BulkImportStatus.Importing);
        if (NextItem() != null) throw new BusinessException(AttendanceErrorCodes.BulkImportInvalidState);
        foreach (var excluded in Items.Where(i => i.Excluded)) excluded.MarkExcludedOutcome();
        ImportsFinishedAtUtc = nowUtc;
        for (var i = 0; i < periods.Count; i++)
            Periods.Add(new BulkImportTaskPeriod(periodIds[i], TenantId, Id, periods[i].Code, periods[i].From, periods[i].To, periods[i].Skip));

        if (HasFileFailure)
        {
            foreach (var p in Periods.Where(p => !p.IsSettled)) p.SetSkip(BulkImportPeriodSkip.FileFailed);
            StopReason = "有文件整份导入失败，本次未自动核算，处理后请到【考勤周期】重算";
            Status = BulkImportStatus.Completed;
            return;
        }
        // 文件里其他期的数据照常导入，只是不自动重算：旧月份可能已经和 HR 对过数，要不要重算由 HR 勾选
        foreach (var p in Periods.Where(p => !p.IsSettled && !RecalculatePeriods.Contains(p.PeriodCode)))
            p.SetSkip(BulkImportPeriodSkip.NotSelected);
        WaitingSinceUtc = nowUtc;
        Status = Periods.Any(p => !p.IsSettled) ? BulkImportStatus.WaitingForJobs : BulkImportStatus.Completed;
    }

    /// <summary>导入已全部结束，但算不出涉及哪些周期：不自动核算，请 HR 手工重算，免得任务一直停在导入中。</summary>
    public virtual void FinishImportsWithoutPlan(DateTime nowUtc)
    {
        FinishImports(nowUtc, Array.Empty<PlannedPeriod>(), Array.Empty<Guid>());
        if (RecalculatePeriods.Count > 0) StopReason ??= "未能自动核算，请到【考勤周期】重算";
    }

    public virtual void BeginRecalculation(DateTime nowUtc, bool waitTimedOut)
    {
        EnsureStatus(BulkImportStatus.WaitingForJobs);
        WaitTimedOut = waitTimedOut;
        WaitingSinceUtc = nowUtc;
        Status = BulkImportStatus.Recalculating;
    }

    public virtual IReadOnlyList<BulkImportTaskPeriod> PendingPeriods() => Periods.Where(p => !p.IsSettled).OrderBy(p => p.DateFrom).ToList();

    public virtual void RecordRun(Guid periodId, Guid runId) => GetPeriod(periodId).SetRun(runId);

    public virtual void SkipPeriod(Guid periodId, BulkImportPeriodSkip skip) => GetPeriod(periodId).SetSkip(skip);

    public virtual void RecordStartFailure(Guid periodId, string errorCode) => GetPeriod(periodId).SetSkip(BulkImportPeriodSkip.StartFailed, errorCode);

    public virtual void CompleteIfSettled()
    {
        if (Status == BulkImportStatus.Recalculating && Periods.All(p => p.IsSettled)) Status = BulkImportStatus.Completed;
    }

    private IEnumerable<BulkImportTaskItem> ActiveItems() => Items.Where(i => !i.Excluded);

    private BulkImportTaskFile GetFile(Guid id) => Files.FirstOrDefault(f => f.Id == id) ?? throw new EntityNotFoundException(typeof(BulkImportTaskFile), id);
    private BulkImportTaskItem GetItem(Guid id) => Items.FirstOrDefault(i => i.Id == id) ?? throw new EntityNotFoundException(typeof(BulkImportTaskItem), id);
    private BulkImportTaskPeriod GetPeriod(Guid id) => Periods.FirstOrDefault(p => p.Id == id) ?? throw new EntityNotFoundException(typeof(BulkImportTaskPeriod), id);

    private void EnsureStatus(params BulkImportStatus[] allowed)
    {
        if (!allowed.Contains(Status)) throw new BusinessException(AttendanceErrorCodes.BulkImportInvalidState);
    }

    private static DateOnly? FirstOfMonth(DateOnly? month) => month is { } m ? new DateOnly(m.Year, m.Month, 1) : null;

    /// <summary>默认只重算所属月份对应的那一期：周期编码与月份同为 yyyy-MM。</summary>
    public static IReadOnlyList<string> DefaultRecalculatePeriods(DateOnly? month)
        => month is { } m ? new[] { m.ToString("yyyy-MM", CultureInfo.InvariantCulture) } : Array.Empty<string>();

    private static IReadOnlyList<string> NormalizePeriods(IEnumerable<string?> codes)
    {
        var list = codes.Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();
        var invalid = list.Where(c => !IsPeriodCode(c)).ToList();
        if (invalid.Count > 0)
            throw new BusinessException(AttendanceErrorCodes.BulkImportInvalidPeriod)
                .WithData("Codes", TextClip.Clip(string.Join("、", invalid.Select(c => c ?? "（空）")), AttendanceConsts.MaxFailureMessageLength)!);
        if (list.Count > AttendanceConsts.MaxBulkImportRecalculatePeriods)
            throw new BusinessException(AttendanceErrorCodes.BulkImportInvalidPeriod).WithData("Codes", $"最多 {AttendanceConsts.MaxBulkImportRecalculatePeriods} 个周期，当前 {list.Count} 个");
        return list!;
    }

    private static bool IsPeriodCode(string? code)
        => code is { Length: 7 } && DateOnly.TryParseExact(code + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Users;
using Volo.Abp.DependencyInjection;
using Volo.Abp.ObjectMapping;

namespace JcStack.Attendance.Import;

/// <summary>把任务和它引用的批次、Run、暂存行拼成一份 DTO：核算进度与待绑定账号都在读取时现查，不存在任务上。</summary>
public class BulkImportPresenter : ITransientDependency
{
    private readonly IImportBatchRepository _batches;
    private readonly IRecalculationRunRepository _runs;
    private readonly IPendingAccountRowRepository _pending;
    private readonly IUserDisplayNameResolver _names;
    private readonly BulkImportManager _manager;
    private readonly IObjectMapper<AttendanceApplicationModule> _mapper;

    public BulkImportPresenter(IImportBatchRepository batches, IRecalculationRunRepository runs, IPendingAccountRowRepository pending,
        IUserDisplayNameResolver names, BulkImportManager manager, IObjectMapper<AttendanceApplicationModule> mapper)
    {
        _batches = batches; _runs = runs; _pending = pending; _names = names; _manager = manager; _mapper = mapper;
    }

    public virtual async Task<BulkImportTaskDto> ToDtoAsync(BulkImportTask task)
    {
        var batchIds = task.Items.SelectMany(i => new[] { i.BatchId, i.PreviewBatchId }).OfType<Guid>().ToList();
        var batches = (await _batches.GetListByIdsAsync(batchIds)).ToDictionary(b => b.Id);
        var warnings = (await _batches.GetBatchWarningRowsAsync(batchIds)).ToLookup(r => r.ImportBatchId);
        var runIds = task.Periods.Select(p => p.RunId).OfType<Guid>().ToList();
        var runs = new Dictionary<Guid, RecalculationRunStatus>();
        foreach (var id in runIds)
            if (await _runs.FindStatusAsync(id) is { } status) runs[id] = status;
        var formal = task.Items.Select(i => i.BatchId).OfType<Guid>().ToList();
        var (accounts, rows) = await _pending.CountByBatchesAsync(formal);
        var names = task.CreatorId is { } creator ? await _names.ResolveAsync(new[] { creator }) : new Dictionary<Guid, string>();

        var dto = new BulkImportTaskDto
        {
            Id = task.Id, Status = task.Status, Source = task.Source, Month = task.Month, RecalculatePeriods = task.RecalculatePeriods.ToList(),
            StartImmediately = task.StartImmediately, StopReason = task.StopReason, WaitTimedOut = task.WaitTimedOut,
            CreatorId = task.CreatorId, CreatorName = task.CreatorId is { } c ? names.GetValueOrDefault(c) : null, CreationTime = task.CreationTime,
            FileCount = task.Files.Count, RunCount = runIds.Count, SkippedPeriodCount = task.Periods.Count(p => p.Skip != null),
            Blockers = task.Status == BulkImportStatus.AwaitingConfirmation ? (await _manager.GetBlockersAsync(task)).ToList() : new List<BulkImportBlocker>(),
            PendingAccountCount = accounts, PendingRowCount = rows,
            Periods = task.Periods.OrderBy(p => p.DateFrom).Select(p => new BulkImportPeriodDto
            {
                PeriodCode = p.PeriodCode, DateFrom = p.DateFrom, DateTo = p.DateTo, RunId = p.RunId,
                RunStatus = p.RunId is { } r && runs.TryGetValue(r, out var s) ? s : null, Skip = p.Skip, ErrorCode = p.ErrorCode
            }).ToList()
        };
        if (task.Status == BulkImportStatus.AwaitingConfirmation)
            dto.EstimatedPeriods = (await _manager.EstimatePeriodsAsync(task))
                .Select(p => new BulkImportPeriodDto { PeriodCode = p.Code, DateFrom = p.From, DateTo = p.To, Skip = p.Skip }).ToList();
        dto.Files = task.Files.OrderBy(f => f.UploadIndex).Select(f => new BulkImportFileDto
        {
            Id = f.Id, UploadIndex = f.UploadIndex, FileName = f.FileName, Length = f.Length, Recognition = f.Recognition,
            SheetNames = f.SheetNames, UnusedSheets = f.UnusedSheets, Message = f.Message,
            Items = task.Items.Where(i => i.FileId == f.Id).OrderBy(i => i.PartIndex).Select(i => ToItemDto(task, i, batches, warnings)).ToList()
        }).ToList();
        return dto;
    }

    public virtual BulkImportTaskSummaryDto ToSummary(BulkImportTask task, IReadOnlyDictionary<Guid, string> names) => new()
    {
        Id = task.Id, Status = task.Status, Source = task.Source, Month = task.Month, RecalculatePeriods = task.RecalculatePeriods.ToList(),
        FileCount = task.Files.Count, RunCount = task.Periods.Count(p => p.RunId != null), SkippedPeriodCount = task.Periods.Count(p => p.Skip != null),
        CreatorId = task.CreatorId, CreatorName = task.CreatorId is { } c ? names.GetValueOrDefault(c) : null, CreationTime = task.CreationTime
    };

    private BulkImportItemDto ToItemDto(BulkImportTask task, BulkImportTaskItem i, IReadOnlyDictionary<Guid, ImportBatch> batches, ILookup<Guid, ImportBatchRow> warnings) => new()
    {
        Id = i.Id, Kind = i.Kind, Sheet = i.Sheet, AuxiliarySheets = i.AuxiliarySheets, Warning = i.Warning, ExecutionOrder = i.ExecutionOrder,
        Excluded = i.Excluded, Previewed = i.Previewed, PreviewFailure = i.PreviewFailure, TotalRows = i.TotalRows, DataFrom = i.DataFrom, DataTo = i.DataTo,
        ParseErrorCount = i.ParseErrorCount, DominantMonth = i.DominantMonth, PreviewBatchId = i.PreviewBatchId, RosterPreviewFailure = i.RosterPreviewFailure,
        PreviewBatch = i.PreviewBatchId is { } p && batches.TryGetValue(p, out var pb) ? ToBatchDto(pb, warnings) : null,
        BatchId = i.BatchId, Batch = i.BatchId is { } b && batches.TryGetValue(b, out var fb) ? ToBatchDto(fb, warnings) : null,
        Outcome = i.Outcome, FailureMessage = i.FailureMessage,
        Issues = task.Issues.Where(x => x.ItemId == i.Id).OrderBy(x => x.Kind).ThenBy(x => x.RowNo)
            .Select(x => new BulkImportIssueDto { Kind = x.Kind, RowNo = x.RowNo, ExternalRecordId = x.ExternalRecordId, Account = x.Account, Message = x.Message, Count = x.Count }).ToList()
    };

    /// <summary>只带计数与整批警告：逐行明细在导入报告页看，这里不重复传。</summary>
    private ImportBatchDto ToBatchDto(ImportBatch batch, ILookup<Guid, ImportBatchRow> warnings)
    {
        var dto = _mapper.Map<ImportBatch, ImportBatchDto>(batch);
        dto.Rows = warnings[batch.Id].Select(r => _mapper.Map<ImportBatchRow, ImportBatchRowDto>(r)).ToList();
        return dto;
    }
}

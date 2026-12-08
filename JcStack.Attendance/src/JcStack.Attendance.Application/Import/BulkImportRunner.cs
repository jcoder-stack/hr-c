using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Localization;
using JcStack.Attendance.OvertimeMachine;
using JcStack.Attendance.Request;
using Microsoft.Extensions.Localization;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.Localization;
using Volo.Abp.Settings;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Import;

/// <summary>
/// 批量导入的逐步推进：每次调用只做一步，返回下一步隔多久再来。每一步各开事务提交，进度记在任务上，作业重试时接着做。
/// 单项导入走现有流水线，行为与单文件导入完全一致；流水线自己开事务，所以调用它时不能包在任务的事务里。
/// 弹性时长卡与文员表不走流水线，交给各自的导入器，落的批次与逐个导入相同。
/// </summary>
public class BulkImportRunner : ITransientDependency
{
    /// <summary>发起重算时遇到的不是业务拒绝的异常，界面按「未能发起」显示。</summary>
    public const string SystemErrorCode = "SystemError";

    private readonly IBulkImportTaskRepository _tasks;
    private readonly BulkImportManager _manager;
    private readonly ImportFileClassifier _classifier;
    private readonly ImportFileParser _parser;
    private readonly AttendanceImportPipeline _pipeline;
    private readonly ILeaveTypeMapProvider _leaveTypes;
    private readonly IGuidGenerator _guids;
    private readonly IUnitOfWorkManager _uow;
    private readonly IStringLocalizer<AttendanceResource> _localizer;
    private readonly ILogger<BulkImportRunner> _logger;
    private readonly ImportFailureRecorder _failures;
    private readonly IImportBatchRepository _batches;
    private readonly RecalculationRunManager _runs;
    private readonly IScheduleRegenerationQueue _queue;
    private readonly IClock _clock;
    private readonly IOptions<AttendanceBulkImportOptions> _options;
    private readonly ISettingProvider _settings;
    private readonly OvertimeMachineImporter _machineImporter;
    private readonly FrontlineSheetImporter _frontlineImporter;
    private readonly FrontlineWorkbookReader _frontlineReader;

    public BulkImportRunner(IBulkImportTaskRepository tasks, BulkImportManager manager, ImportFileClassifier classifier, ImportFileParser parser,
        AttendanceImportPipeline pipeline, ILeaveTypeMapProvider leaveTypes, IGuidGenerator guids, IUnitOfWorkManager uow,
        IStringLocalizer<AttendanceResource> localizer, ILogger<BulkImportRunner> logger, ImportFailureRecorder failures, IImportBatchRepository batches,
        RecalculationRunManager runs, IScheduleRegenerationQueue queue, IClock clock, IOptions<AttendanceBulkImportOptions> options, ISettingProvider settings,
        OvertimeMachineImporter machineImporter, FrontlineSheetImporter frontlineImporter, FrontlineWorkbookReader frontlineReader)
    {
        _tasks = tasks; _manager = manager; _classifier = classifier; _parser = parser; _pipeline = pipeline; _leaveTypes = leaveTypes;
        _guids = guids; _uow = uow; _localizer = localizer; _logger = logger;
        _failures = failures; _batches = batches; _runs = runs; _queue = queue; _clock = clock; _options = options; _settings = settings;
        _machineImporter = machineImporter; _frontlineImporter = frontlineImporter; _frontlineReader = frontlineReader;
    }

    /// <summary>null = 不再推进；TimeSpan.Zero = 立即继续；其余 = 延迟后继续。</summary>
    public virtual async Task<TimeSpan?> AdvanceAsync(Guid taskId)
    {
        var status = await InUowAsync(async () => (await _tasks.GetAsync(taskId)).Status);
        return status switch
        {
            BulkImportStatus.Previewing => await PreviewAsync(taskId),
            BulkImportStatus.Importing => await ImportNextAsync(taskId),
            BulkImportStatus.WaitingForJobs => await WaitForJobsAsync(taskId),
            BulkImportStatus.Recalculating => await RecalculateAsync(taskId),
            _ => null
        };
    }

    private sealed record NextImport(Guid ItemId, ImportKind Kind, BulkImportTaskFile File, string SourceName, Guid BatchId, DateOnly? Month);

    private async Task<TimeSpan?> ImportNextAsync(Guid taskId)
    {
        // 先把批次 Id 记到任务上并提交，再调流水线：执行到一半崩了，重试时按这个 Id 就知道这一项导没导过
        var next = await InUowAsync(async () =>
        {
            var task = await _tasks.GetAsync(taskId);
            var item = task.NextItem();
            if (item == null)
            {
                await FinishImportsAsync(task);
                await _tasks.UpdateAsync(task);
                return null;
            }
            var batchId = task.BeginItem(item.Id, _guids.Create());
            await _tasks.UpdateAsync(task);
            var file = task.Files.Single(f => f.Id == item.FileId);
            var name = task.Items.Count(i => i.FileId == file.Id) > 1 ? $"{file.FileName}（{ImportKindText.Of(item.Kind)}）" : file.FileName;
            return new NextImport(item.Id, item.Kind, file, TextClip.Clip(name, AttendanceConsts.MaxFileNameLength)!, batchId, task.Month);
        });
        if (next == null)
            return await InUowAsync(async () => (await _tasks.GetAsync(taskId)).Status == BulkImportStatus.WaitingForJobs ? TimeSpan.Zero : (TimeSpan?)null);

        var failure = await ImportOneAsync(next);

        return await InUowAsync(async () =>
        {
            var task = await _tasks.GetAsync(taskId);
            if (failure == null) task.CompleteItem(next.ItemId); else task.FailItem(next.ItemId, failure);
            if (task.IsTerminal) await _manager.DeleteContentAsync(task);
            await _tasks.UpdateAsync(task);
            return task.IsTerminal ? (TimeSpan?)null : TimeSpan.Zero;
        });
    }

    /// <summary>返回整份失败的原因；成功返回 null。</summary>
    private async Task<string?> ImportOneAsync(NextImport next)
    {
        var existing = await InUowAsync(() => _batches.FindAsync(next.BatchId, includeDetails: false));
        if (existing != null) return existing.Status == ImportBatchStatus.Failed ? existing.FailureMessage ?? "导入失败" : null;
        try
        {
            var content = await InUowAsync(() => _manager.ReadContentAsync(next.File));
            ImportBatch batch;
            if (!next.Kind.AffectsCalculation())
                batch = await InUowAsync(() => ImportWithoutCalculationAsync(next.Kind, next.SourceName, content, next.Month, dryRun: false, next.BatchId));
            else
            {
                using var stream = new MemoryStream(content, writable: false);
                var parsed = _parser.TryParse(next.Kind, stream, out var reason);
                batch = parsed == null
                    ? await _failures.RecordAsync(next.Kind, next.SourceName, dryRun: false, reason!, next.BatchId)
                    : await _pipeline.RunAsync(new ImportPayload(next.Kind, next.SourceName, DryRun: false, parsed, next.Month, next.BatchId));
            }
            return batch.Status == ImportBatchStatus.Failed ? batch.FailureMessage ?? "导入失败" : null;
        }
        catch (Exception ex)
        {
            return await DescribeAsync(ex);
        }
    }

    /// <summary>弹性时长卡与文员表交给各自的导入器；文员表按锁定月份或表里写的月份导。</summary>
    private async Task<ImportBatch> ImportWithoutCalculationAsync(ImportKind kind, string sourceName, byte[] content, DateOnly? lockedMonth, bool dryRun, Guid? batchId)
    {
        if (kind == ImportKind.OvertimeMachine) return await _machineImporter.ImportAsync(sourceName, content, dryRun, batchId);
        if (kind != ImportKind.FrontlineSheet) throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        var (month, failure) = ChooseFrontlineMonth(content, lockedMonth);
        return failure != null
            ? await _failures.RecordAsync(kind, sourceName, dryRun, failure, batchId)
            : await _frontlineImporter.ImportAsync(sourceName, content, month, dryRun, batchId);
    }

    /// <summary>读不出的文件按导入器的原话失败。</summary>
    private (DateOnly? Month, string? Failure) ChooseFrontlineMonth(byte[] content, DateOnly? lockedMonth)
    {
        List<FrontlineSheet> sheets;
        try { sheets = _frontlineReader.Read(new MemoryStream(content, writable: false)); }
        catch (BusinessException e) when (e.Code == AttendanceErrorCodes.FrontlineSheetInvalid)
        {
            return (null, e.Data["Reason"]?.ToString() ?? "读不出文员表");
        }
        return FrontlineSheetFiles.ChooseMonth(sheets, lockedMonth);
    }

    private async Task FinishImportsAsync(BulkImportTask task)
    {
        IReadOnlyList<PlannedPeriod>? planned = null;
        try
        {
            // 文员表批次也带着周期起止，不排除就会被当成要重算
            var imported = task.Items.Where(i => i.Outcome == BulkImportItemOutcome.Imported && i.BatchId != null && i.Kind.AffectsCalculation())
                .Select(i => i.BatchId!.Value).ToList();
            var ranges = (await _batches.GetListByIdsAsync(imported))
                .Where(b => b.DataFrom != null && b.DataTo != null).Select(b => (b.DataFrom!.Value, b.DataTo!.Value)).ToList();
            planned = await _manager.PlanPeriodsAsync(ranges);
        }
        catch (Exception ex)
        {
            // 导入已经全部做完，算不出周期也要让任务结束，否则作业重试耗尽后任务永远停在导入中，挡住之后所有导入
            _logger.LogError(ex, "批量导入导完后推算受影响周期失败");
        }
        if (planned == null) task.FinishImportsWithoutPlan(_clock.Now);
        else task.FinishImports(_clock.Now, planned, planned.Select(_ => _guids.Create()).ToList());
        if (task.IsTerminal) await _manager.DeleteContentAsync(task);
    }

    private async Task<TimeSpan?> WaitForJobsAsync(Guid taskId) => await InUowAsync(async () =>
    {
        var task = await _tasks.GetAsync(taskId);
        // HR 可能在等待期间放弃了任务
        if (task.Status != BulkImportStatus.WaitingForJobs) return null;
        var pending = await _queue.HasPendingAssignmentFollowUpAsync();
        var waitedTooLong = _clock.Now - task.WaitingSinceUtc!.Value >= _options.Value.MaxWait;
        if (pending && !waitedTooLong) return (TimeSpan?)_options.Value.PollDelay;
        task.BeginRecalculation(_clock.Now, waitTimedOut: pending);
        await _tasks.UpdateAsync(task);
        return TimeSpan.Zero;
    });

    private async Task<TimeSpan?> RecalculateAsync(Guid taskId)
    {
        var pendingIds = await InUowAsync(async () => (await _tasks.GetAsync(taskId)).PendingPeriods().Select(p => p.Id).ToList());
        // 每期一个事务：结算锁是事务级的，一期发起失败不能连累已经排上的期
        foreach (var periodId in pendingIds)
        {
            try
            {
                await InUowAsync(async () =>
                {
                    var task = await _tasks.GetAsync(taskId);
                    if (task.Status != BulkImportStatus.Recalculating) return;
                    await TryStartAsync(task, task.Periods.Single(p => p.Id == periodId));
                    await _tasks.UpdateAsync(task);
                });
            }
            catch (Exception ex)
            {
                // 不是业务拒绝的异常，重试多半还是一样，交给作业重试会让任务卡在核算中、挡住之后所有批量导入。
                // 这一期的事务已丢弃（发起到一半写下的东西不提交），另开事务记「未能发起」
                _logger.LogError(ex, "批量导入发起整期重算失败");
                await InUowAsync(async () =>
                {
                    var task = await _tasks.GetAsync(taskId);
                    if (task.Status != BulkImportStatus.Recalculating) return;
                    task.RecordStartFailure(periodId, SystemErrorCode);
                    await _tasks.UpdateAsync(task);
                });
            }
        }

        return await InUowAsync(async () =>
        {
            var task = await _tasks.GetAsync(taskId);
            if (task.Status != BulkImportStatus.Recalculating) return null;
            if (task.PendingPeriods().Count > 0)
            {
                if (_clock.Now - task.WaitingSinceUtc!.Value < _options.Value.MaxWait) return (TimeSpan?)_options.Value.PollDelay;
                foreach (var p in task.PendingPeriods().ToList()) task.RecordStartFailure(p.Id, AttendanceErrorCodes.BulkImportWaitTimeout);
            }
            task.CompleteIfSettled();
            if (task.IsTerminal) await _manager.DeleteContentAsync(task);
            await _tasks.UpdateAsync(task);
            return null;
        });
    }

    /// <summary>发起一期整期重算；被拒时按原因决定跳过、记失败，或留着下一轮再试。</summary>
    private async Task TryStartAsync(BulkImportTask task, BulkImportTaskPeriod period)
    {
        try
        {
            var run = await _runs.StartAsync(period.DateFrom, period.DateTo, null);
            task.RecordRun(period.Id, run.Id);
        }
        catch (BusinessException ex) when (ex.Code == AttendanceErrorCodes.RecalculationAlreadyRunning)
        {
            // 已有的 Run 可能只覆盖部分员工或部分日期，从外面分不出来，所以不采用：留到下一轮，等它结束后自己发起整期全员的 Run
        }
        catch (BusinessException ex) when (ex.Code == AttendanceErrorCodes.SettlementBusy)
        {
            // 另一个重算或封账正在提交，下一轮再试
        }
        catch (BusinessException ex) when (ex.Code == AttendanceErrorCodes.PeriodClosed)
        {
            task.SkipPeriod(period.Id, BulkImportPeriodSkip.Closed);
        }
        catch (BusinessException ex)
        {
            task.RecordStartFailure(period.Id, ex.Code ?? nameof(BusinessException));
        }
    }

    private async Task<TimeSpan?> PreviewAsync(Guid taskId)
    {
        await InUowAsync(async () =>
        {
            var task = await _tasks.GetAsync(taskId);
            foreach (var file in task.Files.Where(f => f.Recognition == null).ToList())
            {
                var classification = await ClassifyAsync(file);
                task.Recognize(file.Id, classification, classification.Parts.Select(_ => _guids.Create()).ToList());
            }
            var leaveTypes = await _leaveTypes.GetAsync();
            foreach (var item in task.Items.Where(i => !i.Previewed).ToList())
            {
                var (parsed, failure) = await ParseAsync(task, item, leaveTypes);
                if (parsed == null) { task.RecordItemPreviewFailure(item.Id, failure!); continue; }
                task.RecordItemPreview(item.Id, parsed.Facts);
                foreach (var e in parsed.Errors)
                    task.AddIssue(_guids.Create(), item.Id, BulkImportIssueKind.ParseError, e.RowNo, e.ExternalRecordId, e.EmployeeExternalId, e.Message, 1);
                foreach (var (leaveType, count) in parsed.UnmappedLeaveTypes)
                    task.AddIssue(_guids.Create(), item.Id, BulkImportIssueKind.UnmappedLeaveType, null, null, null, leaveType, count);
            }
            await _tasks.UpdateAsync(task);
        });

        // 花名册试运行走流水线自己的事务，放在任务事务之外：它失败不能连累已存下的识别与解析结果
        var rosters = await InUowAsync(async () =>
        {
            var task = await _tasks.GetAsync(taskId);
            return task.ItemsAwaitingRosterPreview().Select(i => (Item: i.Id, File: task.Files.Single(f => f.Id == i.FileId), task.Month)).ToList();
        });
        foreach (var (itemId, file, month) in rosters)
        {
            var (previewBatchId, failure) = await DryRunAsync(ImportKind.HrRoster, file, month!.Value);
            await InUowAsync(async () =>
            {
                var task = await _tasks.GetAsync(taskId);
                task.RecordRosterPreview(itemId, previewBatchId, failure);
                await _tasks.UpdateAsync(task);
            });
        }

        // 排班表试运行按导入前的员工档案跑：同一批花名册里的新人此时还没建档，会显示成未建档
        var schedules = await InUowAsync(async () =>
        {
            var task = await _tasks.GetAsync(taskId);
            return task.ItemsAwaitingScheduleTrial().Select(i => (Item: i.Id, File: task.Files.Single(f => f.Id == i.FileId), task.Month)).ToList();
        });
        foreach (var (itemId, file, month) in schedules)
        {
            var (previewBatchId, failure) = await DryRunAsync(ImportKind.Schedule, file, month);
            await InUowAsync(async () =>
            {
                var task = await _tasks.GetAsync(taskId);
                task.RecordRosterPreview(itemId, previewBatchId, failure);
                await _tasks.UpdateAsync(task);
            });
        }

        return await InUowAsync(async () =>
        {
            var task = await _tasks.GetAsync(taskId);
            task.AssignExecutionOrder();
            task.CompletePreview(await _manager.GetBlockersAsync(task));
            await _tasks.UpdateAsync(task);
            return task.Status == BulkImportStatus.Importing ? TimeSpan.Zero : (TimeSpan?)null;
        });
    }

    private async Task<(Guid? BatchId, string? Failure)> DryRunAsync(ImportKind kind, BulkImportTaskFile file, DateOnly? month)
    {
        try
        {
            using var stream = new MemoryStream(await InUowAsync(() => _manager.ReadContentAsync(file)), writable: false);
            var parsed = _parser.TryParse(kind, stream, out var reason);
            if (parsed == null) return (null, reason);
            var batch = await _pipeline.RunAsync(new ImportPayload(kind, file.FileName, DryRun: true, parsed, month));
            return (batch.Id, batch.Status == ImportBatchStatus.Failed ? batch.FailureMessage : null);
        }
        catch (Exception ex)
        {
            return (null, await DescribeAsync(ex));
        }
    }

    /// <summary>识别器自己已把读不开的文件判为无法读取；这里兜住其余异常，免得一份文件让整个预览反复重试。</summary>
    private async Task<FileClassification> ClassifyAsync(BulkImportTaskFile file)
    {
        try
        {
            return _classifier.Classify(file.FileName, await _manager.ReadContentAsync(file));
        }
        catch (Exception ex)
        {
            return FileClassification.Unreadable(await DescribeAsync(ex));
        }
    }

    private sealed record ParsedPreview(ItemPreview Facts, IReadOnlyList<ImportRowError> Errors, IReadOnlyList<(string LeaveType, int Count)> UnmappedLeaveTypes);

    /// <summary>先把要记的东西全算出来再写进任务：中途抛异常时不会留下记了一半的问题行，整项按预览失败记。</summary>
    private async Task<(ParsedPreview? Preview, string? Failure)> ParseAsync(BulkImportTask task, BulkImportTaskItem item, IReadOnlyDictionary<string, LeaveType> leaveTypes)
    {
        try
        {
            var file = task.Files.Single(f => f.Id == item.FileId);
            var content = await _manager.ReadContentAsync(file);
            if (!item.Kind.AffectsCalculation())
            {
                // 试运行另开事务：导入器出错不能连累任务事务里已记下的识别与解析结果
                var trial = await InUowAsync(() => ImportWithoutCalculationAsync(item.Kind, file.FileName, content, task.Month, dryRun: true, batchId: null));
                return trial.Status == ImportBatchStatus.Failed
                    ? (null, trial.FailureMessage ?? "导入失败")
                    : (new ParsedPreview(new ItemPreview(trial.TotalRows, trial.DataFrom, trial.DataTo, 0, null, null), Array.Empty<ImportRowError>(), Array.Empty<(string, int)>()), null);
            }
            using var stream = new MemoryStream(content, writable: false);
            var result = _parser.TryParse(item.Kind, stream, out var failure);
            if (result == null) return (null, failure);
            var errors = result.Errors.OrderBy(e => e.RowNo).Take(AttendanceConsts.MaxBulkPreviewIssues).ToList();
            var unmapped = result is ApprovalParseResult<LeaveRow> leaves
                ? leaves.Rows.Where(r => !leaveTypes.ContainsKey(r.LeaveTypeText)).GroupBy(r => r.LeaveTypeText).OrderBy(g => g.Key).Select(g => (g.Key, g.Count())).ToList()
                : new List<(string, int)>();
            return (new ParsedPreview(ImportPreviewFacts.Of(result, task.Month), errors, unmapped), null);
        }
        catch (Exception ex)
        {
            return (null, await DescribeAsync(ex));
        }
    }

    /// <summary>业务异常按本地化文本给 HR 看（占位符用异常数据填上）；其他异常只写日志，界面给一句不含内部细节的话。</summary>
    private async Task<string> DescribeAsync(Exception ex)
    {
        if (ex is BusinessException { Code: { } code } business)
        {
            // 后台作业没有请求文化，不指定会落到资源的默认语言（英文）；按租户默认语言出文本
            var language = await _settings.GetOrNullAsync(LocalizationSettingNames.DefaultLanguage);
            using (CultureHelper.Use(string.IsNullOrWhiteSpace(language) ? "zh-Hans" : language))
            {
                var text = _localizer[code].Value;
                foreach (var key in business.Data.Keys) text = text.Replace("{" + key + "}", business.Data[key]?.ToString());
                return text;
            }
        }
        _logger.LogError(ex, "批量导入的一项执行失败");
        return "导入时发生系统错误，详见服务器日志";
    }

    private async Task<T> InUowAsync<T>(Func<Task<T>> action)
    {
        using var uow = _uow.Begin(requiresNew: true, isTransactional: true);
        var result = await action();
        await uow.CompleteAsync();
        return result;
    }

    private async Task InUowAsync(Func<Task> action)
    {
        using var uow = _uow.Begin(requiresNew: true, isTransactional: true);
        await action();
        await uow.CompleteAsync();
    }
}

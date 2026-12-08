using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.OvertimeMachine;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Sync;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Content;

namespace JcStack.Attendance.Import;

[Authorize(AttendancePermissions.Imports.Default)]
public class ImportAppService : AttendanceAppService, IImportAppService
{
    private readonly IImportBatchRepository _batches;
    private readonly ImportBatchManager _manager;
    private readonly ImportFileParser _parser;
    private readonly ImportFailureRecorder _failures;
    private readonly IBulkImportTaskRepository _bulkTasks;
    private readonly AttendanceImportPipeline _pipeline;
    private readonly ImportTemplateBuilder _templates;
    private readonly ScheduleBatchRecalculator _scheduleRecalculator;
    private readonly IAttendancePeriodRepository _periods;
    private readonly ImportFormatRegistry _formats;

    public ImportAppService(IImportBatchRepository batches, ImportBatchManager manager, ImportFileParser parser, ImportFailureRecorder failures,
        IBulkImportTaskRepository bulkTasks, AttendanceImportPipeline pipeline, ImportTemplateBuilder templates, ScheduleBatchRecalculator scheduleRecalculator,
        IAttendancePeriodRepository periods, ImportFormatRegistry formats)
    {
        _batches = batches; _manager = manager; _parser = parser; _failures = failures; _bulkTasks = bulkTasks; _pipeline = pipeline; _templates = templates;
        _scheduleRecalculator = scheduleRecalculator; _periods = periods; _formats = formats;
    }

    [Authorize(AttendancePermissions.Imports.Create)]
    public virtual async Task<ImportBatchDto> ImportAsync(ImportFileInput input)
    {
        var kind = input.Kind!.Value;
        // 批量导入正在逐项导时插进来一份文件，会打乱它「花名册先于一切」的顺序；不进核算的种类不受它影响
        if (kind.AffectsCalculation() && await _bulkTasks.FindActiveAsync() is { Status: BulkImportStatus.Importing })
            throw new BusinessException(AttendanceErrorCodes.BulkImportRunning);
        var fileName = TextClip.Clip(string.IsNullOrWhiteSpace(input.File.FileName) ? $"{kind}.xlsx" : input.File.FileName!, AttendanceConsts.MaxFileNameLength)!;
        // 加班机导出的是旧版 .xls
        var acceptsXls = kind == ImportKind.OvertimeMachine;
        if (!fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) && !(acceptsXls && fileName.EndsWith(".xls", StringComparison.OrdinalIgnoreCase)))
            throw new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid).WithData("Reason", acceptsXls ? "只支持 .xls 与 .xlsx" : "只支持 .xlsx");
        var content = await ImportUploadReader.ReadAsync(input.File, AttendanceConsts.MaxImportFileBytes)
            ?? throw new BusinessException(AttendanceErrorCodes.ImportFileTooLarge);

        if (kind.IsReconcileSource())
            return ToDto(await LazyServiceProvider.LazyGetRequiredService<FrontlineSheetImporter>().ImportAsync(fileName, content, input.Month, input.DryRun), includeRows: true);
        if (kind == ImportKind.OvertimeMachine)
            return ToDto(await LazyServiceProvider.LazyGetRequiredService<OvertimeMachineImporter>().ImportAsync(fileName, content, input.DryRun), includeRows: true);

        using var stream = new MemoryStream(content, writable: false);
        var parsed = _parser.TryParse(kind, stream, out var failureReason);
        if (parsed == null) return ToDto(await _failures.RecordAsync(kind, fileName, input.DryRun, failureReason!), includeRows: true);
        var batch = await _pipeline.RunAsync(new ImportPayload(kind, fileName, input.DryRun, parsed, input.Month));
        var dto = ToDto(batch, includeRows: true);
        if (kind == ImportKind.Schedule && !batch.DryRun && batch.Status == ImportBatchStatus.Imported)
            await RecalculateScheduleAsync(dto, await _scheduleRecalculator.FindScopeAsync(batch.Id));
        return dto;
    }

    /// <summary>
    /// 逐个导入、撤回排班表之后跟着重算涉及的人，与批量补卡一致；批量导入不走这里，它按勾选的周期整期重算。
    /// 没有重算权限就只导入，由界面提示找有权限的人重算。
    /// </summary>
    private async Task RecalculateScheduleAsync(ImportBatchDto dto, ScheduleBatchScope? scope)
    {
        if (scope == null) return;
        if (!await LazyServiceProvider.LazyGetRequiredService<IPermissionChecker>().IsGrantedAsync(AttendancePermissions.Calculation.Recalculate))
        {
            dto.RecalculationNotPermitted = true;
            return;
        }
        dto.RecalculatingEmployees = await _scheduleRecalculator.RequestAsync(scope);
    }

    public virtual async Task<IRemoteStreamContent> GetTemplateAsync(ImportKind kind)
        => new RemoteStreamContent(await _templates.BuildAsync(kind), _templates.FileNameOf(kind),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");

    public virtual async Task<ImportBatchDto> GetAsync(Guid id) => await ToDetailDtoAsync(await _batches.GetAsync(id));

    private async Task<ImportBatchDto> ToDetailDtoAsync(ImportBatch batch)
    {
        var dto = ToDto(batch, includeRows: true);
        dto.Periods = await PeriodsOfAsync(batch);
        // 文员表哪一批都能单独回滚，不存在被更晚批次挡住
        if (batch.CanRollback && !batch.Kind.IsReconcileSource())
        {
            var latest = await _batches.FindLatestAsync(batch.Kind, ImportBatchOrigin.Upload);
            if (latest != null && latest.Id != batch.Id) dto.SupersededByBatchId = latest.Id;
        }
        return dto;
    }

    /// <summary>弹性时长卡只供弹性时长统计，不落到任何周期；目录类里只有 HR 花名册有区间。</summary>
    private async Task<List<ImportBatchPeriodDto>> PeriodsOfAsync(ImportBatch batch)
    {
        if (batch.DryRun || batch.Status != ImportBatchStatus.Imported || batch.Kind == ImportKind.OvertimeMachine || !batch.Kind.HasDateCoverage()
            || batch.DataFrom is not { } from || batch.DataTo is not { } to)
            return new List<ImportBatchPeriodDto>();
        return (await _periods.GetListAsync(from, to)).OrderBy(p => p.DateFrom)
            .Select(p => new ImportBatchPeriodDto { Code = p.Code, IsClosed = p.IsClosed }).ToList();
    }

    public virtual async Task<ImportFormatsDto> GetFormatsAsync() => new()
    {
        Formats = Enum.GetValues<ImportKind>().Where(k => !k.IsRetiredUpload()).Select(k => new ImportFormatDto
        {
            Kind = k,
            Expectations = _formats.ExpectationsOf(k).ToList(),
            HasTemplate = ImportTemplateBuilder.HasTemplate(k),
            AffectsCalculation = k.AffectsCalculation()
        }).ToList(),
        WeComAutoSyncTimes = await WeComAutoSyncTimesAsync()
    };

    /// <summary>连接没配完整时到点也同步不了，不算自动同步。</summary>
    private async Task<List<string>> WeComAutoSyncTimesAsync()
    {
        if (await LazyServiceProvider.LazyGetRequiredService<WeComConnectionReader>().ReadAsync() == null) return new List<string>();
        return WeComAutoSyncSchedule.Parse(await SettingProvider.GetOrNullAsync(AttendanceSettings.WeComAutoSyncTimes)).Select(WeComAutoSyncSchedule.Text).ToList();
    }

    public virtual async Task<PagedResultDto<ImportBatchDto>> GetListAsync(GetImportBatchListInput input)
    {
        var count = await _batches.GetCountAsync(input.Kind, input.Filter, input.Origin);
        var items = await _batches.GetPagedListAsync(input.Kind, input.Filter, input.SkipCount, input.MaxResultCount, input.Origin);
        return new PagedResultDto<ImportBatchDto>(count, items.Select(b => ToDto(b, includeRows: false)).ToList());
    }

    [Authorize(AttendancePermissions.Imports.Rollback)]
    public virtual async Task<ImportBatchDto> RollbackAsync(Guid id)
    {
        var batch = await _batches.GetAsync(id);
        var scope = batch.Kind == ImportKind.Schedule && batch.CanRollback ? await _scheduleRecalculator.FindScopeAsync(batch.Id) : null;
        await _manager.RollbackAsync(batch);
        var dto = await ToDetailDtoAsync(batch);
        await RecalculateScheduleAsync(dto, scope);
        return dto;
    }

    private ImportBatchDto ToDto(ImportBatch batch, bool includeRows)
    {
        var dto = ObjectMapper.Map<ImportBatch, ImportBatchDto>(batch);
        if (includeRows && batch.Rows != null)
            dto.Rows = batch.Rows.OrderBy(r => r.RowNo).Select(r => ObjectMapper.Map<ImportBatchRow, ImportBatchRowDto>(r)).ToList();
        if (includeRows && batch.Skips != null)
            dto.Skips = batch.Skips.OrderByDescending(x => x.Count).ThenBy(x => x.Reason)
                .Select(x => ObjectMapper.Map<ImportBatchSkip, ImportBatchSkipDto>(x)).ToList();
        return dto;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Services;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Import;

public sealed record BulkImportUpload(string FileName, byte[]? Content)
{
    /// <summary>Office 打开文件时留下的锁文件（<c>~$</c> 开头）不是数据，各入口都不计入也不导入。</summary>
    public static bool IsOfficeLockFile(string fileName) => Path.GetFileName(fileName).StartsWith("~$", StringComparison.Ordinal);
}

/// <summary>批量导入任务的创建与人工操作（改选项、移出、开始、放弃）；每一步之后的推进交给后台作业。</summary>
public class BulkImportManager : DomainService
{
    private readonly IBulkImportTaskRepository _tasks;
    private readonly IImportBatchRepository _batches;
    private readonly IBlobContainer<BulkImportFileContainer> _blobs;
    private readonly IBackgroundJobManager _jobs;
    private readonly IAttendancePeriodRepository _periods;
    private readonly IClosedPeriodGuard _closed;
    private readonly ISettingProvider _settings;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IBulkImportCreationLock _creationLock;

    public BulkImportManager(IBulkImportTaskRepository tasks, IImportBatchRepository batches, IBlobContainer<BulkImportFileContainer> blobs, IBackgroundJobManager jobs,
        IAttendancePeriodRepository periods, IClosedPeriodGuard closed, ISettingProvider settings, ITenantTimeZoneProvider tenantTimeZone,
        IBulkImportCreationLock creationLock)
    {
        _tasks = tasks; _batches = batches; _blobs = blobs; _jobs = jobs;
        _periods = periods; _closed = closed; _settings = settings; _tenantTimeZone = tenantTimeZone; _creationLock = creationLock;
    }

    /// <summary>这些数据区间涉及哪些周期、哪些要跳过。预览时的预估与导完后的实际发起用同一份，免得两边说的不一致。</summary>
    public virtual async Task<IReadOnlyList<PlannedPeriod>> PlanPeriodsAsync(IReadOnlyList<(DateOnly From, DateOnly To)> ranges)
    {
        if (ranges.Count == 0) return Array.Empty<PlannedPeriod>();
        var from = ranges.Min(r => r.From);
        var to = ranges.Max(r => r.To);
        var startDay = await _settings.GetAsync<int>(AttendanceSettings.PeriodStartDay);
        var stored = (await _periods.GetListAsync(from, to)).Select(p => new PeriodRange(p.Code, p.DateFrom, p.DateTo)).ToList();
        var closed = await _closed.GetClosedRangesAsync(from, to);
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        return BulkImportPeriodPlanner.Plan(ranges, stored, closed, startDay, today);
    }

    public virtual Task<IReadOnlyList<PlannedPeriod>> EstimatePeriodsAsync(BulkImportTask task)
        => PlanPeriodsAsync(task.Items.Where(i => !i.Excluded && i.Kind.AffectsCalculation() && i.DataFrom != null && i.DataTo != null)
            .Select(i => (i.DataFrom!.Value, i.DataTo!.Value)).ToList());

    public virtual async Task<BulkImportTask> CreateAsync(BulkImportSource source, IReadOnlyList<BulkImportUpload> uploads, DateOnly? month, IReadOnlyList<string> recalculatePeriods, bool startImmediately)
    {
        // 连点两下或开了两个页签时两个请求会同时到这里；后到的先等前一个提交，再查就能看到它的任务，返回已有任务的 Id
        await _creationLock.AcquireAsync();
        if (await _tasks.FindActiveAsync() is { } active)
            throw new BusinessException(AttendanceErrorCodes.BulkImportAlreadyActive).WithData("Id", active.Id);
        // 读目录作业与 MCP 也可能把锁文件带进来
        var kept = uploads.Where(u => !BulkImportUpload.IsOfficeLockFile(u.FileName)).ToList();
        if (kept.Count == 0) throw new BusinessException(AttendanceErrorCodes.BulkImportNoFiles);
        if (kept.Count > AttendanceConsts.MaxBulkImportFiles || kept.Sum(u => u.Content?.LongLength ?? 0) > AttendanceConsts.MaxBulkImportBytes)
            throw TooLarge();

        var task = new BulkImportTask(GuidGenerator.Create(), CurrentTenant.Id, source, month, recalculatePeriods, startImmediately);
        var firstByHash = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var upload in kept)
        {
            var fileId = GuidGenerator.Create();
            var name = TextClip.Clip(Path.GetFileName(upload.FileName), AttendanceConsts.MaxFileNameLength)!;
            if (upload.Content == null)
            {
                task.AddFile(fileId, name, "", 0, null);
                task.MarkFile(fileId, FileRecognition.Unreadable, $"文件超过 {AttendanceConsts.MaxImportFileBytes / 1024 / 1024} MB");
                continue;
            }
            var hash = Convert.ToHexString(SHA256.HashData(upload.Content));
            if (firstByHash.TryGetValue(hash, out var first))
            {
                task.AddFile(fileId, name, hash, upload.Content.LongLength, null);
                task.MarkFile(fileId, FileRecognition.Duplicate, $"与「{first}」内容相同");
                continue;
            }
            firstByHash[hash] = name;
            var blobName = $"{task.Id:N}/{fileId:N}";
            await _blobs.SaveAsync(blobName, upload.Content);
            task.AddFile(fileId, name, hash, upload.Content.LongLength, blobName);
        }
        await _tasks.InsertAsync(task);
        await RequestAdvanceAsync(task);
        return task;
    }

    public virtual async Task ChangeOptionsAsync(BulkImportTask task, DateOnly? month, IReadOnlyList<string> recalculatePeriods)
    {
        if (task.ChangeOptions(month, recalculatePeriods)) await RequestAdvanceAsync(task);
    }

    public virtual async Task SetExcludedAsync(BulkImportTask task, Guid itemId, bool excluded)
    {
        if (task.SetExcluded(itemId, excluded)) await RequestAdvanceAsync(task);
    }

    public virtual async Task StartAsync(BulkImportTask task)
    {
        task.Start(await GetBlockersAsync(task));
        await RequestAdvanceAsync(task);
    }

    public virtual async Task DiscardAsync(BulkImportTask task)
    {
        task.Discard();
        await DeleteContentAsync(task);
    }

    public virtual async Task<IReadOnlyList<BulkImportBlocker>> GetBlockersAsync(BulkImportTask task)
        => task.GetBlockers(rosterEverImported: await _batches.FindEarliestHrRosterMonthAsync() != null);

    public virtual async Task<byte[]> ReadContentAsync(BulkImportTaskFile file)
        => await _blobs.GetAllBytesAsync(file.BlobName ?? throw new BusinessException(AttendanceErrorCodes.BulkImportInvalidState));

    /// <summary>文件里有姓名，任务一结束就删，不长期留存。</summary>
    public virtual async Task DeleteContentAsync(BulkImportTask task)
    {
        foreach (var file in task.Files.Where(f => f.BlobName != null)) await _blobs.DeleteAsync(file.BlobName!);
    }

    private async Task RequestAdvanceAsync(BulkImportTask task) => await _jobs.EnqueueAsync(new AdvanceBulkImportArgs(CurrentTenant.Id, task.Id));

    private static BusinessException TooLarge() => new BusinessException(AttendanceErrorCodes.BulkImportTooLarge)
        .WithData("MaxFiles", AttendanceConsts.MaxBulkImportFiles).WithData("MaxMb", AttendanceConsts.MaxBulkImportBytes / 1024 / 1024);
}

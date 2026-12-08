using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Users;

namespace JcStack.Attendance.Settlement;

/// <summary>一线文员表从数据源导入进来：一份文件一个批次，读出所选月份的表存给一线人员对账，不碰任何核算数据。</summary>
public class FrontlineSheetImporter : ITransientDependency
{
    private readonly IAttendancePeriodRepository _periods;
    private readonly IImportBatchRepository _batches;
    private readonly ImportBatchManager _manager;
    private readonly ImportFailureRecorder _failures;
    private readonly FrontlineWorkbookReader _reader;
    private readonly IReconcileSnapshotRepository _snapshots;
    private readonly IGuidGenerator _guids;
    private readonly ICurrentTenant _tenant;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;

    public FrontlineSheetImporter(IAttendancePeriodRepository periods, IImportBatchRepository batches, ImportBatchManager manager, ImportFailureRecorder failures,
        FrontlineWorkbookReader reader, IReconcileSnapshotRepository snapshots, IGuidGenerator guids, ICurrentTenant tenant, ICurrentUser user, IClock clock)
    {
        _periods = periods; _batches = batches; _manager = manager; _failures = failures; _reader = reader;
        _snapshots = snapshots; _guids = guids; _tenant = tenant; _user = user; _clock = clock;
    }

    /// <param name="batchId">批量导入事先记下的批次 Id：重试时按它判断这份导过没有；不传则新生成。</param>
    public virtual async Task<ImportBatch> ImportAsync(string fileName, byte[] content, DateOnly? month, bool dryRun, Guid? batchId = null)
    {
        if (month is not { } m) throw new BusinessException(AttendanceErrorCodes.ImportMonthRequired);
        var monthStart = new DateOnly(m.Year, m.Month, 1);
        var period = (await _periods.GetListAsync(monthStart, monthStart.AddMonths(1).AddDays(-1)))
            .Where(p => p.DateFrom.Year == m.Year && p.DateFrom.Month == m.Month).OrderBy(p => p.DateFrom).FirstOrDefault();
        if (period == null)
            return await _failures.RecordAsync(ImportKind.FrontlineSheet, fileName, dryRun, $"{monthStart:yyyy年M月} 还没有考勤周期，先建周期再导入文员表", batchId);

        List<FrontlineSheet> sheets;
        try { sheets = _reader.Read(new MemoryStream(content, writable: false)); }
        catch (BusinessException e) when (e.Code == AttendanceErrorCodes.FrontlineSheetInvalid)
        {
            return await _failures.RecordAsync(ImportKind.FrontlineSheet, fileName, dryRun, e.Data["Reason"]?.ToString() ?? "读不出文员表", batchId);
        }

        var reasons = sheets.Select(s => (Sheet: s, Skip: FrontlineSheetFiles.SkipReason(s, monthStart))).ToList();
        var used = reasons.Where(r => r.Skip == null).Select(r => r.Sheet).ToList();
        if (used.Count == 0)
        {
            var why = reasons.Count == 0 ? "文件里没有工作表" : string.Join("；", reasons.Select(r => $"{r.Sheet.SheetName}：{r.Skip}"));
            return await _failures.RecordAsync(ImportKind.FrontlineSheet, fileName, dryRun, $"文件里没有 {monthStart:yyyy年M月} 可用的文员表（{why}）", batchId);
        }

        var batch = _manager.Create(ImportKind.FrontlineSheet, fileName, dryRun, batchId);
        // 只记要 HR 看一眼的表：没用上的（及原因）与用上了但有提醒的（如星期行对不上）
        var rowNo = 0;
        foreach (var (sheet, skip) in reasons)
        {
            rowNo++;
            if (skip != null) batch.AddRow(_guids.Create(), rowNo, ImportRowOutcome.Skipped, null, null, $"表「{sheet.SheetName}」没用：{skip}");
            else if (sheet.Note != null) batch.AddRow(_guids.Create(), rowNo, ImportRowOutcome.Warning, null, null, $"表「{sheet.SheetName}」：{sheet.Note}");
        }
        var people = used.Sum(s => s.People.Count);
        batch.Complete(total: people, created: people, updated: 0, revoked: 0, skipped: 0, failed: 0, period.DateFrom, period.DateTo);
        await _batches.InsertAsync(batch, autoSave: true);

        if (!dryRun)
        {
            var snapshot = new ReconcileSnapshot(_guids.Create(), _tenant.Id, period.Code, ReconcileSnapshotKind.FrontlineSheets, batch.Id);
            snapshot.Replace(fileName, FrontlineSnapshot.Serialize(used.Select(s => new FrontlineUpload(fileName, s))), _clock.Now, _user.Id);
            await _snapshots.InsertAsync(snapshot, autoSave: true);
        }
        return batch;
    }
}

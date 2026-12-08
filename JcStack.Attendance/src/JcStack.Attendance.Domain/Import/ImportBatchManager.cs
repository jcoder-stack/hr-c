using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Volo.Abp.Domain.Services;
using Volo.Abp;

namespace JcStack.Attendance.Import;

public class ImportBatchManager : DomainService
{
    private readonly IImportBatchRepository _batches;
    private readonly IPunchRecordRepository _punches;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly IMakeupRequestRepository _makeups;
    private readonly IEmployeeRuleObservationRepository _observations;
    private readonly EmployeeRuleSpanManager _ruleSpans;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IScheduleOverrideRepository _overrides;
    private readonly ScheduleRegenerationRequester _regeneration;
    private readonly IPendingAccountRowRepository _pendingRows;

    protected IClosedPeriodGuard ClosedPeriods => LazyServiceProvider.LazyGetRequiredService<IClosedPeriodGuard>();

    public ImportBatchManager(IImportBatchRepository batches, IPunchRecordRepository punches, ILeaveRequestRepository leaves,
        IOutingRequestRepository outings, IBusinessTripRequestRepository trips, IMakeupRequestRepository makeups,
        IEmployeeRuleObservationRepository observations, EmployeeRuleSpanManager ruleSpans,
        IEmployeeAssignmentRepository assignments, IScheduleOverrideRepository overrides, ScheduleRegenerationRequester regeneration,
        IPendingAccountRowRepository pendingRows)
    {
        _batches = batches; _punches = punches; _leaves = leaves; _outings = outings; _trips = trips; _makeups = makeups;
        _observations = observations; _ruleSpans = ruleSpans;
        _assignments = assignments; _overrides = overrides; _regeneration = regeneration;
        _pendingRows = pendingRows;
    }

    /// <summary><paramref name="id"/> 由批量导入预先生成并存到任务上：作业重试时按它判断这一项是否已经导过。</summary>
    public virtual ImportBatch Create(ImportKind kind, string fileName, bool dryRun, Guid? id = null,
        ImportBatchOrigin origin = ImportBatchOrigin.Upload, Guid? syncRunId = null, Guid? employeeId = null)
        => new(id ?? GuidGenerator.Create(), CurrentTenant.Id, kind, fileName, dryRun, origin, syncRunId, employeeId);

    /// <summary>计数覆盖全部结果，但只把需要人工关注的行（Failed/Revoked/Warning，以及标记 ForceReport 的 Created / Skipped / Updated 行）落库为报告行。</summary>
    public virtual void Record(ImportBatch batch, IReadOnlyList<ImportOutcome> outcomes, DateOnly? dataFrom, DateOnly? dataTo)
    {
        foreach (var o in outcomes.Where(o => o.ReportOutcome != null).OrderBy(o => o.RowNo))
            batch.AddRow(GuidGenerator.Create(), o.RowNo, o.ReportOutcome!.Value, o.ExternalRecordId, o.EmployeeExternalId, o.Message ?? o.Action.ToString());

        // 跳过按原因归并计数：逐行落库「这个槽位没有卡」是噪音，一个不说原因的跳过数又判断不了该不该担心
        foreach (var g in outcomes.Where(o => o.Action == ImportAction.Skipped).GroupBy(o => o.SkipReason).OrderBy(g => g.Key))
            batch.AddSkip(GuidGenerator.Create(), g.Key, g.Count());
        batch.Complete(
            total: outcomes.Count(o => o.RowNo > 0),
            created: outcomes.Count(o => o.Action == ImportAction.Created),
            updated: outcomes.Count(o => o.Action == ImportAction.Updated),
            revoked: outcomes.Count(o => o.Action == ImportAction.Revoked),
            skipped: outcomes.Count(o => o.Action == ImportAction.Skipped),
            failed: outcomes.Count(o => o.Action == ImportAction.Failed),
            dataFrom, dataTo);
    }

    /// <summary>只删除本批创建的记录；补卡批次连带删除其生成的打卡记录，避免残留孤立打卡。</summary>
    public virtual async Task RollbackAsync(ImportBatch batch)
    {
        // 就地更新的花名册/离职批次没有「本批创建的记录」，与「先重开周期 / 先回滚更晚的批次」都无关，单独报错
        if (batch.Kind.IsDirectorySource()) throw new BusinessException(AttendanceErrorCodes.ImportBatchRollbackNotSupported).WithData("Kind", batch.Kind);
        if (batch.Origin == ImportBatchOrigin.Sync) throw new BusinessException(AttendanceErrorCodes.ImportBatchFromSync);

        // 本就不可回滚的批次（干跑、已回滚）让 MarkRolledBack 报它自己的错误码——「先重开周期」对它们不是解法
        // 文员表不进核算：哪一批都能单独拿掉，也不受封账限制
        if (batch.CanRollback && !batch.Kind.IsReconcileSource())
        {
            // 宽窗口导出让同一申请出现在相邻批次里：只删「创建批次」的记录会把更晚批次已确认的申请一起删掉，
            // 所以同类批次只能从最新的一批往回退
            // 排班表导入只新增不更新，同一记录不会跨批出现，从哪一批回退都不会误删别批的行。
            // 同步批次本身不可回滚，也不挡上传批次：同步对已有记录要么不动、要么就地更新，不会让记录改挂到同步批次名下
            if (batch.Kind != ImportKind.Schedule)
            {
                var latest = await _batches.FindLatestAsync(batch.Kind, ImportBatchOrigin.Upload);
                if (latest != null && latest.Id != batch.Id)
                    throw new BusinessException(AttendanceErrorCodes.ImportBatchSuperseded).WithData("LatestBatchId", latest.Id);
            }

            // 封账后逐日重算会跳过该区间、月报快照也已定格，删掉进过快照的记录会让两者对不上账；
            // 封账早于导入的周期，其快照里不可能有本批记录，删掉不影响定格结果，只拦先导入后封账的周期
            if (batch.Kind.AffectsCalculation() && batch.DataFrom is { } from && batch.DataTo is { } to)
            {
                var hit = (await ClosedPeriods.GetClosedRangesAsync(from, to)).Intersecting(from, to)
                    .FirstOrDefault(r => r.ClosedAtUtc == null || r.ClosedAtUtc > batch.CreationTime);
                if (hit != null) throw new BusinessException(AttendanceErrorCodes.PeriodClosed).WithData("Code", hit.Code);
            }
        }

        batch.MarkRolledBack();
        // 本批暂存的未绑定行随批次一起撤销，否则绑定后会把已回滚的数据补回来
        await _pendingRows.DeleteByBatchAsync(batch.Id);
        switch (batch.Kind)
        {
            case ImportKind.Punch:
                await _punches.DeleteByBatchAsync(batch.Id);
                await LazyServiceProvider.LazyGetRequiredService<IWeComRawPunchRowRepository>().DeleteByBatchAsync(batch.Id);
                // 规则段是观测的派生结果：撤掉本批观测后按剩余批次重并，只由本批带来的段随之消失
                var observed = await _observations.GetEmployeeIdsByBatchAsync(batch.Id);
                var observedRange = await _observations.GetDateRangeByBatchAsync(batch.Id);
                await _observations.DeleteByBatchAsync(batch.Id);
                if (observedRange is { } range) await _ruleSpans.RebuildAsync(observed, range, clearWindow: true);
                break;
            case ImportKind.Leave: await _leaves.DeleteByBatchAsync(batch.Id); break;
            case ImportKind.Outing: await _outings.DeleteByBatchAsync(batch.Id); break;
            case ImportKind.BusinessTrip: await _trips.DeleteByBatchAsync(batch.Id); break;
            case ImportKind.Makeup:
                var requests = await _makeups.GetListByBatchAsync(batch.Id);
                await _punches.DeleteByIdsAsync(requests.Where(r => r.CreatedPunchRecordId.HasValue).Select(r => r.CreatedPunchRecordId!.Value).ToList());
                await _makeups.DeleteByBatchAsync(batch.Id);
                break;
            case ImportKind.Schedule:
                var assignments = await _assignments.GetListByBatchAsync(batch.Id);
                var overrides = await _overrides.GetListByBatchAsync(batch.Id);
                await _assignments.DeleteByBatchAsync(batch.Id);
                await _overrides.DeleteByBatchAsync(batch.Id);
                await RequestScheduleRegenerationAsync(assignments, overrides);
                break;
            case ImportKind.Overtime:
                var overtimeRequests = LazyServiceProvider.LazyGetRequiredService<IOvertimeRequestRepository>();
                await overtimeRequests.DeleteManyAsync(await overtimeRequests.GetListByBatchAsync(batch.Id));
                break;
            case ImportKind.FrontlineSheet:
                await LazyServiceProvider.LazyGetRequiredService<Settlement.IReconcileSnapshotRepository>().DeleteByBatchAsync(batch.Id);
                break;
            case ImportKind.OvertimeMachine:
                await LazyServiceProvider.LazyGetRequiredService<OvertimeMachine.IOvertimeMachinePunchRepository>().DeleteByBatchAsync(batch.Id);
                break;
            default: throw new BusinessException(AttendanceErrorCodes.ImportKindUnsupported).WithData("Kind", batch.Kind);
        }
        await _batches.UpdateAsync(batch);
    }

    /// <summary>删掉分配与覆盖后那几天的排班要按剩下的配置重算，否则表里还留着按本批排出来的班。</summary>
    private async Task RequestScheduleRegenerationAsync(IReadOnlyCollection<EmployeeAssignment> assignments, IReadOnlyCollection<ScheduleOverride> overrides)
    {
        var employeeIds = assignments.Select(a => a.EmployeeId).Concat(overrides.Select(o => o.TargetId)).Distinct().ToList();
        if (employeeIds.Count == 0) return;

        var from = assignments.Select(a => a.EffectiveDate).Concat(overrides.Select(o => o.Date)).Min();
        // 无止期的分配没有上界，整段重排窗口都要重算
        var to = assignments.Any(a => a.ExpiryDate == null)
            ? (DateOnly?)null
            : assignments.Select(a => a.ExpiryDate!.Value).Concat(overrides.Select(o => o.Date)).Max();
        await _regeneration.RequestAsync(employeeIds, from, to);
    }
}

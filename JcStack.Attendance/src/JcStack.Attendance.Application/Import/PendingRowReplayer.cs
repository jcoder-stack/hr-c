using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Timing;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;

namespace JcStack.Attendance.Import;

/// <summary>一次补入的结果；<see cref="SkippedOther"/> 含重复分钟、已有补卡、失败等没写入的行，<see cref="BatchIds"/> 只列补入后有新建或更新记录的批次。</summary>
public sealed record ReplayResult(int Created, int Updated, int SkippedClosed, int SkippedOther, IReadOnlyList<Guid> BatchIds);

/// <summary>
/// 账号绑定后把它的暂存行补入各自的原批次：以原批次 Id 走原导入器，回滚原批次时补入的记录随之删除。
/// 不过月份闸门——这些行在原批次导入时已经过了闸门。已回滚或失败的批次的暂存行直接丢弃。
/// 调用方与绑定在同一事务里调用。
/// </summary>
public class PendingRowReplayer : ITransientDependency
{
    private readonly IPendingAccountRowRepository _pendingRows;
    private readonly IImportBatchRepository _batches;
    private readonly PunchImporter _punchImporter;
    private readonly LeaveImporter _leaveImporter;
    private readonly OutingImporter _outingImporter;
    private readonly BusinessTripImporter _tripImporter;
    private readonly MakeupImporter _makeupImporter;
    private readonly EmployeeRuleSpanManager _ruleSpans;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IGuidGenerator _guidGenerator;

    public PendingRowReplayer(IPendingAccountRowRepository pendingRows, IImportBatchRepository batches,
        PunchImporter punchImporter, LeaveImporter leaveImporter, OutingImporter outingImporter, BusinessTripImporter tripImporter, MakeupImporter makeupImporter,
        EmployeeRuleSpanManager ruleSpans, ITenantTimeZoneProvider tenantTimeZone, IGuidGenerator guidGenerator)
    {
        _pendingRows = pendingRows; _batches = batches;
        _punchImporter = punchImporter; _leaveImporter = leaveImporter; _outingImporter = outingImporter; _tripImporter = tripImporter; _makeupImporter = makeupImporter;
        _ruleSpans = ruleSpans; _tenantTimeZone = tenantTimeZone; _guidGenerator = guidGenerator;
    }

    public virtual async Task<ReplayResult> ReplayAsync(string account, Guid employeeId, CancellationToken cancellationToken = default)
    {
        Check.NotNullOrWhiteSpace(account, nameof(account));
        var rows = await _pendingRows.GetListByAccountAsync(account, cancellationToken);
        if (rows.Count == 0) return new ReplayResult(0, 0, 0, 0, Array.Empty<Guid>());

        var tz = await _tenantTimeZone.GetAsync();
        var employeeIds = new Dictionary<string, Guid>(StringComparer.Ordinal) { [account] = employeeId };
        var outcomes = new List<ImportOutcome>();
        var replayed = new List<Guid>();
        // 早于花名册起点的审批行不补入，随账号的暂存行一并清除，只计为跳过
        var rosterStart = await _batches.FindEarliestHrRosterMonthAsync(cancellationToken);
        var beforeStart = rows.Count(r => PendingRowCodec.IsBeforeRosterStart(r.Kind, r.Payload, rosterStart));
        rows = rows.Where(r => !PendingRowCodec.IsBeforeRosterStart(r.Kind, r.Payload, rosterStart)).ToList();

        foreach (var perBatch in rows.GroupBy(r => r.ImportBatchId))
        {
            var batch = await _batches.FindAsync(perBatch.Key, includeDetails: true, cancellationToken);
            if (batch is not { Status: ImportBatchStatus.Imported }) continue;

            var batchOutcomes = new List<ImportOutcome>();
            foreach (var perKind in perBatch.GroupBy(r => r.Kind))
            {
                var ordered = perKind.ToList();
                batchOutcomes.AddRange(perKind.Key switch
                {
                    ImportKind.Punch => await ReplayPunchesAsync(ordered, employeeId, employeeIds, batch.Id, batch.Origin, tz, cancellationToken),
                    ImportKind.Leave => await ReplayApprovalsAsync(ordered, _leaveImporter, employeeIds, batch.Id, tz),
                    ImportKind.Outing => await ReplayApprovalsAsync(ordered, _outingImporter, employeeIds, batch.Id, tz),
                    ImportKind.BusinessTrip => await ReplayApprovalsAsync(ordered, _tripImporter, employeeIds, batch.Id, tz),
                    ImportKind.Makeup => await ReplayApprovalsAsync(ordered, _makeupImporter, employeeIds, batch.Id, tz),
                    _ => throw new BusinessException(AttendanceErrorCodes.ImportKindUnsupported).WithData("Kind", perKind.Key)
                });
            }

            Record(batch, batchOutcomes);
            await _batches.UpdateAsync(batch, cancellationToken: cancellationToken);
            outcomes.AddRange(batchOutcomes);
            if (batchOutcomes.Any(o => o.Action is ImportAction.Created or ImportAction.Updated)) replayed.Add(batch.Id);
        }

        await _pendingRows.DeleteByAccountAsync(account, cancellationToken);
        var skipped = outcomes.Where(o => o.Action == ImportAction.Skipped).ToList();
        return new ReplayResult(
            Created: outcomes.Count(o => o.Action == ImportAction.Created),
            Updated: outcomes.Count(o => o.Action == ImportAction.Updated),
            SkippedClosed: skipped.Count(o => o.SkipReason == ImportSkipReason.PeriodClosed),
            SkippedOther: skipped.Count(o => o.SkipReason != ImportSkipReason.PeriodClosed) + outcomes.Count(o => o.Action == ImportAction.Failed) + beforeStart,
            BatchIds: replayed);
    }

    private async Task<IReadOnlyList<ImportOutcome>> ReplayPunchesAsync(IReadOnlyList<PendingAccountRow> rows, Guid employeeId,
        IReadOnlyDictionary<string, Guid> employeeIds, Guid batchId, ImportBatchOrigin origin, TimeZoneInfo tz, CancellationToken cancellationToken)
    {
        var punches = rows.Where(r => !PendingRowCodec.IsSnapshot(r.Payload)).Select(r => PendingRowCodec.DecodePunch(r.Payload)).OrderBy(r => r.RowNo).ToList();
        var snapshots = rows.Where(r => PendingRowCodec.IsSnapshot(r.Payload)).Select(r => PendingRowCodec.DecodeSnapshot(r.Payload)).ToList();

        var plan = await _punchImporter.PlanAsync(new PunchParseResult(punches, Array.Empty<ImportRowError>(), snapshots, null), employeeIds, batchId, tz);
        await _punchImporter.ApplyAsync(plan);

        // 与导入时同一口径：快照逐日落成规则段，挂在原批次上，回滚原批次时一并撤掉
        var observations = snapshots.Where(s => RuleNameKey.HasRuleName(s.RuleName)).OrderBy(s => s.Date).Select(s => (s.Date, RuleName: s.RuleName!)).ToList();
        if (observations.Count > 0)
            await _ruleSpans.RecordManyAsync(batchId, origin,
                new Dictionary<Guid, IReadOnlyCollection<(DateOnly Date, string RuleName)>> { [employeeId] = observations }, cancellationToken,
                snapshots.Where(s => s.RuleId.HasValue).GroupBy(s => s.Date).ToDictionary(g => (employeeId, g.Key), g => g.Last().RuleId!.Value));
        return plan.Outcomes;
    }

    private static async Task<IReadOnlyList<ImportOutcome>> ReplayApprovalsAsync<TRow, TRequest>(IReadOnlyList<PendingAccountRow> rows,
        ImportedRequestImporter<TRow, TRequest> importer, IReadOnlyDictionary<string, Guid> employeeIds, Guid batchId, TimeZoneInfo tz)
        where TRow : IApprovalRow where TRequest : ImportedRequestBase
    {
        var parsed = rows.Select(r => PendingRowCodec.DecodeApproval<TRow>(r.Payload)).OrderBy(r => r.RowNo).ToList();
        var plan = await importer.PlanAsync(new ApprovalParseResult<TRow>(parsed, Array.Empty<ImportRowError>()), employeeIds, batchId, tz);
        await importer.ApplyAsync(plan);
        return plan.Outcomes;
    }

    /// <summary>补入的行原本都计在「未绑定」跳过里：写入的转成新建 / 更新 / 失败，仍被跳过的改记真实原因，需要人看的照常落报告行。</summary>
    private void Record(ImportBatch batch, IReadOnlyList<ImportOutcome> outcomes)
    {
        foreach (var o in outcomes.Where(o => o.ReportOutcome != null).OrderBy(o => o.RowNo))
            batch.AddRow(_guidGenerator.Create(), o.RowNo, o.ReportOutcome!.Value, o.ExternalRecordId, o.EmployeeExternalId, o.Message ?? o.Action.ToString());

        var created = outcomes.Count(o => o.Action == ImportAction.Created);
        var updated = outcomes.Count(o => o.Action == ImportAction.Updated);
        var failed = outcomes.Count(o => o.Action == ImportAction.Failed);
        batch.RecordReplay(created, updated, created + updated + failed, failed);
        foreach (var g in outcomes.Where(o => o.Action == ImportAction.Skipped).GroupBy(o => o.SkipReason).OrderBy(g => g.Key))
            batch.ReclassifyNotBoundSkips(_guidGenerator.Create(), g.Key, g.Count());
    }
}

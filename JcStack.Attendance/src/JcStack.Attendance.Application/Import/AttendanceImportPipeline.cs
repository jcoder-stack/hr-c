using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using JcStack.Attendance.OvertimeMachine;

namespace JcStack.Attendance.Import;

/// <summary>
/// 与数据来源无关的导入编排：账号绑定 → 目录同步 → 计划 / 应用 → 暂存未绑定行 → 预警 → 规则观测 → 批次记录 → 落库。
/// 只认已解析好的行，怎么拿到这些行（读 xlsx 还是调企微 API）由调用方决定。
/// </summary>
public class AttendanceImportPipeline : ITransientDependency
{
    private readonly IImportBatchRepository _batches;
    private readonly ImportBatchManager _manager;
    private readonly EmployeeDirectorySync _directory;
    private readonly PunchImporter _punchImporter;
    private readonly LeaveImporter _leaveImporter;
    private readonly OutingImporter _outingImporter;
    private readonly BusinessTripImporter _tripImporter;
    private readonly MakeupImporter _makeupImporter;
    private readonly RosterImporter _rosterImporter;
    private readonly TerminationImporter _terminationImporter;
    private readonly TagImporter _tagImporter;
    private readonly ScheduleImporter _scheduleImporter;
    private readonly HrRosterImporter _hrRosterImporter;
    private readonly RosterAssignmentWriter _rosterAssignments;
    private readonly HrRosterImportedGate _rosterGate;
    private readonly EmploymentChangeRescheduler _employmentRescheduler;
    private readonly ScheduleRegenerationRequester _scheduleRegeneration;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IAttendanceGroupRepository _groups;
    private readonly ScheduleHorizonManager _horizon;
    private readonly RuleNameMatcher _ruleNameMatcher;
    private readonly EmployeeRuleSpanManager _ruleSpans;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly ICancellationTokenProvider _cancellationTokenProvider;
    private readonly IClock _clock;
    private readonly IBackgroundJobManager _jobs;
    private readonly IEmployeeRepository _employees;
    private readonly ICurrentTenant _currentTenant;
    private readonly WeComAccountBinder _binder;
    private readonly IPendingAccountRowRepository _pendingRows;
    private readonly IGuidGenerator _guidGenerator;
    private readonly PendingRowReplayer _replayer;
    private readonly OvertimeRequestImporter _overtimeImporter;
    private readonly OvertimeMachinePersonManager _overtimeMachinePeople;

    public AttendanceImportPipeline(IImportBatchRepository batches, ImportBatchManager manager, EmployeeDirectorySync directory,
        PunchImporter punchImporter, LeaveImporter leaveImporter, OutingImporter outingImporter, BusinessTripImporter tripImporter, MakeupImporter makeupImporter,
        RosterImporter rosterImporter, TerminationImporter terminationImporter, TagImporter tagImporter, ScheduleImporter scheduleImporter, EmploymentChangeRescheduler employmentRescheduler, ScheduleRegenerationRequester scheduleRegeneration,
        ITenantTimeZoneProvider tenantTimeZone, IEmployeeAssignmentRepository assignments, IAttendanceGroupRepository groups, ScheduleHorizonManager horizon,
        RuleNameMatcher ruleNameMatcher, EmployeeRuleSpanManager ruleSpans,
        IUnitOfWorkManager unitOfWorkManager, ICancellationTokenProvider cancellationTokenProvider, IClock clock,
        IBackgroundJobManager jobs, ICurrentTenant currentTenant, IEmployeeRepository employees,
        HrRosterImporter hrRosterImporter, RosterAssignmentWriter rosterAssignments, HrRosterImportedGate rosterGate,
        WeComAccountBinder binder, IPendingAccountRowRepository pendingRows, IGuidGenerator guidGenerator, PendingRowReplayer replayer, OvertimeRequestImporter overtimeImporter,
        OvertimeMachinePersonManager overtimeMachinePeople)
    {
        _batches = batches; _manager = manager; _directory = directory;
        _punchImporter = punchImporter; _leaveImporter = leaveImporter; _outingImporter = outingImporter; _tripImporter = tripImporter; _makeupImporter = makeupImporter;
        _rosterImporter = rosterImporter; _terminationImporter = terminationImporter; _tagImporter = tagImporter; _scheduleImporter = scheduleImporter; _employmentRescheduler = employmentRescheduler; _scheduleRegeneration = scheduleRegeneration;
        _tenantTimeZone = tenantTimeZone; _assignments = assignments; _groups = groups; _horizon = horizon; _ruleNameMatcher = ruleNameMatcher; _ruleSpans = ruleSpans;
        _unitOfWorkManager = unitOfWorkManager; _cancellationTokenProvider = cancellationTokenProvider; _clock = clock;
        _jobs = jobs; _currentTenant = currentTenant; _employees = employees;
        _hrRosterImporter = hrRosterImporter; _rosterAssignments = rosterAssignments; _rosterGate = rosterGate;
        _binder = binder; _pendingRows = pendingRows; _guidGenerator = guidGenerator; _replayer = replayer; _overtimeImporter = overtimeImporter;
        _overtimeMachinePeople = overtimeMachinePeople;
    }

    private sealed record Run(List<ImportOutcome> Outcomes, DateOnly? DataFrom, DateOnly? DataTo, IReadOnlyList<(DateOnly From, DateOnly To)>? AffectedRanges = null);

    /// <summary>文件里的一行（或一条规则快照）及其账号、日期区间；暂存时以 <see cref="From"/> 作为行日期。
    /// <see cref="DedupeKey"/> 只在暂存时用得上，账号绑定判断（<see cref="SeenAccounts"/>）用不到，未计算时传空字符串即可。</summary>
    private sealed record SourceRow(string Account, string? Name, DateOnly From, DateOnly To, object Row, string DedupeKey);

    public virtual async Task<ImportBatch> RunAsync(ImportPayload payload) => (await RunWithOutcomesAsync(payload)).Batch;

    public virtual async Task<ImportRunResult> RunWithOutcomesAsync(ImportPayload payload)
    {
        // 导入一旦开始就要跑到底：客户端超时或断开会让 ABP 仓储沿请求令牌取消，而外层请求级 UOW 的提交
        // 也挂在同一个令牌上——几十秒的写入在最后一步被撤销，前端还看不到批次。所以这里不理会请求取消，
        // 并用自己的事务性 UOW 提交，让批次落库、由列表页告知结果
        using var _ = _cancellationTokenProvider.Use(CancellationToken.None);
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var batch = _manager.Create(payload.Kind, payload.SourceName, payload.DryRun, payload.BatchId, payload.Origin, payload.SyncRunId, payload.EmployeeId);
        var tz = await _tenantTimeZone.GetAsync();
        var dryRun = payload.DryRun;

        var run = payload.Kind switch
        {
            ImportKind.Punch => await ImportPunchAsync((PunchParseResult)payload.Parsed, batch, tz, dryRun),
            ImportKind.Leave => await ImportApprovalAsync((ApprovalParseResult<LeaveRow>)payload.Parsed, _leaveImporter, batch, tz, dryRun),
            ImportKind.Outing => await ImportApprovalAsync((ApprovalParseResult<OutingRow>)payload.Parsed, _outingImporter, batch, tz, dryRun),
            ImportKind.BusinessTrip => await ImportApprovalAsync((ApprovalParseResult<BusinessTripRow>)payload.Parsed, _tripImporter, batch, tz, dryRun),
            ImportKind.Makeup => await ImportApprovalAsync((ApprovalParseResult<MakeupRow>)payload.Parsed, _makeupImporter, batch, tz, dryRun),
            ImportKind.Roster => await ImportRosterAsync((RosterParseResult)payload.Parsed, dryRun),
            ImportKind.Termination => await ImportTerminationAsync((TerminationParseResult)payload.Parsed, dryRun),
            ImportKind.Tag => await ImportTagAsync((TagParseResult)payload.Parsed, dryRun),
            ImportKind.Schedule => await ImportScheduleAsync((ScheduleParseResult)payload.Parsed, batch, dryRun),
            ImportKind.HrRoster => await ImportHrRosterAsync((HrRosterParseResult)payload.Parsed, payload.Month, batch, dryRun),
            ImportKind.Overtime => await ImportOvertimeAsync((OvertimeParseResult)payload.Parsed, batch, dryRun),
            _ => throw new BusinessException(AttendanceErrorCodes.ImportKindUnsupported).WithData("Kind", payload.Kind)
        };
        // 接口同步的数据区间是这次查询覆盖的范围，查不到行也算覆盖过，不看实际拉到的行
        var (dataFrom, dataTo) = (payload.CoveredRange?.From ?? run.DataFrom, payload.CoveredRange?.To ?? run.DataTo);
        if (payload.RangeFollowsChanges)
        {
            if (run.DataFrom is { } from && (dataFrom is null || from < dataFrom)) dataFrom = from;
            if (run.DataTo is { } to && (dataTo is null || to > dataTo)) dataTo = to;
        }
        _manager.Record(batch, run.Outcomes, dataFrom, dataTo);

        await _batches.InsertAsync(batch);
        await uow.CompleteAsync(CancellationToken.None);
        return new ImportRunResult(batch, run.Outcomes, run.AffectedRanges ?? Array.Empty<(DateOnly, DateOnly)>());
    }

    private async Task<Run> ImportPunchAsync(PunchParseResult parsed, ImportBatch batch, TimeZoneInfo tz, bool dryRun)
    {
        await _rosterGate.EnsureRosterImportedAsync();
        var latestSnapshot = parsed.Snapshots.GroupBy(s => s.Account).ToDictionary(g => g.Key, g => g.MaxBy(s => s.Date)!);
        var entries = parsed.Rows.Select(r => r.Account).Distinct()
            .Select(a => new DirectoryEntry(a, latestSnapshot.GetValueOrDefault(a)?.RuleName, latestSnapshot.GetValueOrDefault(a)?.ShiftText)).ToList();

        var binding = await _binder.BindAsync(SeenAccounts(parsed.Rows.Select(r => new SourceRow(r.Account, r.Name, r.Date, r.Date, r, ""))), dryRun);
        var directory = await _directory.LookupAsync(entries, dryRun);
        var plan = await _punchImporter.PlanAsync(parsed, directory.EmployeeIdsByAccount, batch.Id, tz);
        if (!dryRun)
        {
            await _punchImporter.ApplyAsync(plan);
            if (parsed.RawRows != null) await _punchImporter.SaveRawRowsAsync(parsed.RawRows, batch.Id);
            // 没打卡的槽位导入时也不落库，不必暂存；快照随行暂存，补入时才能一并记规则段
            var staged = parsed.Rows.Where(r => r.HasPunch).Select(r => new SourceRow(r.Account, r.Name, r.Date, r.Date, r, DedupeKeyFor(r)))
                .Concat(parsed.Snapshots.Select(s => new SourceRow(s.Account, null, s.Date, s.Date, s, DedupeKeyFor(s))))
                .ToList();
            await ClearStagedRowsInFileAsync(batch.Kind, staged, directory);
            await ReplayAutoBoundAsync(binding, directory);
            await StageUnboundRowsAsync(batch, staged, plan.Outcomes, directory, binding);
        }

        var outcomes = WithIgnoredSkips(plan.Outcomes, binding);
        var offset = (int)tz.GetUtcOffset(_clock.Now).TotalHours;
        if (parsed.DeclaredUtcOffsetHours is int declared && declared != offset)
            outcomes.Add(new ImportOutcome(0, ImportAction.Warning, null, null, $"文件声明 UTC{declared:+#;-#;+0}，租户时区 {tz.Id} 偏移 UTC{offset:+#;-#;+0}，请确认时区设置"));
        AddBindingWarnings(outcomes, directory, binding, dryRun);
        await AddUnassignedWarningAsync(outcomes, directory.EmployeeIdsByAccount, plan.DataFrom, plan.DataTo, parsed.Snapshots);
        await AddUnknownRuleNameWarningAsync(outcomes, parsed.Snapshots, directory.EmployeeIdsByAccount);
        await AddRuleSwitchWarningAsync(outcomes, directory.EmployeeIdsByAccount, parsed.Snapshots, plan.DataFrom, plan.DataTo);
        await AddSuspectedRehireWarningAsync(outcomes, parsed.Rows, directory.EmployeeIdsByAccount);
        if (!dryRun) await RecordRuleSpansAsync(batch.Id, batch.Origin, directory.EmployeeIdsByAccount, parsed.Snapshots, CancellationToken.None);
        return new Run(outcomes, plan.DataFrom, plan.DataTo);
    }

    /// <summary>花名册就地建人、改档案；新人与调部门的人要对部门 / 标签规则，入离职日期变了要重排。</summary>
    private async Task<Run> ImportRosterAsync(RosterParseResult parsed, bool dryRun)
    {
        var plan = await _rosterImporter.RunAsync(parsed, dryRun);
        if (!dryRun)
        {
            if (plan.ReconcileEmployeeIds.Count > 0)
                await _jobs.EnqueueAsync(new ReconcileAssignmentRulesArgs(_currentTenant.Id, plan.ReconcileEmployeeIds.Distinct().ToList()));
            if (plan.Changed.Count > 0) await _employmentRescheduler.RequestAsync(plan.Changed);
        }
        return new Run(plan.Outcomes, null, null);
    }

    /// <summary>HR 花名册：先改员工档案，再按当月考勤组写花名册分配；新人与调部门的人对账兜底规则，入离职变了要重排，分配变了要重生成排班；加班机上还没对应的人按新名单再认一次。</summary>
    private async Task<Run> ImportHrRosterAsync(HrRosterParseResult parsed, DateOnly? month, ImportBatch batch, bool dryRun)
    {
        if (month is not { } m) throw new BusinessException(AttendanceErrorCodes.ImportMonthRequired);
        var monthStart = new DateOnly(m.Year, m.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);

        var plan = await _hrRosterImporter.RunAsync(parsed, monthStart, dryRun);
        var assignments = await _rosterAssignments.ApplyAsync(monthStart, plan.Members, batch.Id, dryRun);
        var outcomes = plan.Outcomes.Concat(assignments.Warnings).ToList();
        if (!dryRun)
        {
            if (plan.ReconcileEmployeeIds.Count > 0)
                await _jobs.EnqueueAsync(new ReconcileAssignmentRulesArgs(_currentTenant.Id, plan.ReconcileEmployeeIds.Distinct().ToList()));
            if (plan.Changed.Count > 0) await _employmentRescheduler.RequestAsync(plan.Changed);
            if (assignments.AffectedEmployeeIds.Count > 0)
                await _scheduleRegeneration.RequestAsync(assignments.AffectedEmployeeIds, monthStart, null);
            // 按姓名查员工走数据库，先把本次新建的员工写下去
            await _unitOfWorkManager.Current!.SaveChangesAsync();
            await _overtimeMachinePeople.AutoAssignAsync();
        }
        return new Run(outcomes, monthStart, monthEnd);
    }

    /// <summary>离职记录登记已建档员工的离职日期与状态，未建档的账号建成离职员工；离职日期变了要重排，新建的离职员工没有排班，不用重排。</summary>
    private async Task<Run> ImportTerminationAsync(TerminationParseResult parsed, bool dryRun)
    {
        var plan = await _terminationImporter.RunAsync(parsed, dryRun);
        if (!dryRun && plan.Changed.Count > 0) await _employmentRescheduler.RequestAsync(plan.Changed);
        return new Run(plan.Outcomes, null, null);
    }

    /// <summary>标签成员有进出，名下标签规则管的人就变了：按进出的人对账并重排。</summary>
    private async Task<Run> ImportTagAsync(TagParseResult parsed, bool dryRun)
    {
        var plan = await _tagImporter.RunAsync(parsed, dryRun);
        if (!dryRun && plan.ReconcileEmployeeIds.Count > 0)
            await _jobs.EnqueueAsync(new ReconcileAssignmentRulesArgs(_currentTenant.Id, plan.ReconcileEmployeeIds.ToList()));
        return new Run(plan.Outcomes, null, null);
    }

    /// <summary>排班表只建分配与覆盖：同样不建人；落库后整批重排一次，排班表刷新即见结果。</summary>
    private async Task<Run> ImportScheduleAsync(ScheduleParseResult parsed, ImportBatch batch, bool dryRun)
    {
        await _rosterGate.EnsureRosterImportedAsync();
        var plan = await _scheduleImporter.PlanAsync(parsed, batch.Id);
        if (!dryRun)
        {
            await _scheduleImporter.ApplyAsync(plan);
            if (plan.AffectedEmployeeIds.Count > 0 && plan.DataFrom is { } from)
                await _scheduleRegeneration.RequestAsync(plan.AffectedEmployeeIds.ToList(), from, plan.DataTo);
        }
        return new Run(plan.Outcomes.ToList(), plan.DataFrom, plan.DataTo);
    }

    /// <summary>加班申请只落申请单；计入月报的加班在汇总时按核对结果现算，不必重算日结果。</summary>
    private async Task<Run> ImportOvertimeAsync(OvertimeParseResult parsed, ImportBatch batch, bool dryRun)
    {
        var plan = await _overtimeImporter.PlanAsync(parsed, batch.Id);
        if (!dryRun) await _overtimeImporter.ApplyAsync(plan);
        return new Run(plan.Outcomes.ToList(), plan.DataFrom, plan.DataTo);
    }

    private async Task<Run> ImportApprovalAsync<TRow, TRequest>(ApprovalParseResult<TRow> parsed, ImportedRequestImporter<TRow, TRequest> importer, ImportBatch batch, TimeZoneInfo tz, bool dryRun)
        where TRow : IApprovalRow where TRequest : ImportedRequestBase
    {
        await _rosterGate.EnsureRosterImportedAsync();
        // 先于账号绑定过滤：花名册启用前的历史审批不能产生待绑定账号或暂存行
        var beforeStart = new List<ImportOutcome>();
        if (await _batches.FindEarliestHrRosterMonthAsync() is { } rosterStart)
        {
            var kept = new List<TRow>();
            foreach (var r in parsed.Rows)
            {
                if (ApprovalRowRange.Of(r).To < rosterStart)
                    beforeStart.Add(new ImportOutcome(r.RowNo, ImportAction.Skipped, r.ExternalRecordId, r.Account, "早于花名册起始月份", SkipReason: ImportSkipReason.BeforeRosterStart));
                else kept.Add(r);
            }
            parsed = parsed with { Rows = kept };
        }
        var entries = parsed.Rows.Select(r => r.Account).Distinct().Select(a => new DirectoryEntry(a, null, null)).ToList();
        var rows = parsed.Rows.Select(r =>
        {
            var (from, to) = ApprovalRowRange.Of(r);
            return new SourceRow(r.Account, r.Head.ApplicantName, from, to, r, DedupeKeyFor(r));
        }).ToList();
        var binding = await _binder.BindAsync(SeenAccounts(rows), dryRun);
        var directory = await _directory.LookupAsync(entries, dryRun);
        var plan = await importer.PlanAsync(parsed, directory.EmployeeIdsByAccount, batch.Id, tz);
        if (!dryRun)
        {
            await importer.ApplyAsync(plan);
            await ClearStagedRowsInFileAsync(batch.Kind, rows, directory);
            await ReplayAutoBoundAsync(binding, directory);
            await StageUnboundRowsAsync(batch, rows, plan.Outcomes, directory, binding);
        }
        var outcomes = WithIgnoredSkips(plan.Outcomes, binding);
        outcomes.AddRange(beforeStart);
        AddBindingWarnings(outcomes, directory, binding, dryRun);
        await AddUnassignedWarningAsync(outcomes, directory.EmployeeIdsByAccount, plan.DataFrom, plan.DataTo);
        return new Run(outcomes, plan.DataFrom, plan.DataTo, plan.AffectedRanges);
    }

    /// <summary>企微显示在职、还在打卡，系统却登记为离职：多半是返聘了或离职登记错了，列给 HR 核对。</summary>
    private async Task AddSuspectedRehireWarningAsync(List<ImportOutcome> outcomes, IReadOnlyList<PunchRow> rows, IReadOnlyDictionary<string, Guid> employeeIds)
    {
        if (employeeIds.Count == 0) return;
        var byAccount = new Dictionary<string, Employee>(StringComparer.Ordinal);
        foreach (var employee in await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, employeeIds.Keys.ToList()))
            foreach (var ext in employee.ExternalIds.Where(x => x.Provider == ExternalIdProvider.WeCom))
                byAccount[ext.Value] = employee;
        var found = SuspectedRehireDetector.Find(rows, byAccount, await _employees.GetLatestRosterSeenOnAsync());
        if (found.Count == 0) return;
        var shown = string.Join("、", found.Take(20).Select(f => $"{f.Account}（离职 {f.LeaveDate:yyyy-MM-dd}，最后打卡 {f.LastPunchDate:yyyy-MM-dd}）")) + (found.Count > 20 ? " …" : "");
        outcomes.Add(new ImportOutcome(0, ImportAction.Warning, null, null,
            $"{found.Count} 人企微显示在职且有打卡，系统却登记为离职且仍在最近一次花名册：疑似返聘或离职登记有误，请在员工页登记返聘或核对离职日期：{shown}"));
    }

    /// <summary>导入只落记录不建分配；没有考勤组分配的员工不会被排班和核算，提前告诉 HR。
    /// 企微规则分配要等本批落库后才按快照重建，此刻还查不到；快照里所属规则已登记对应组的员工，重建后就有分配，不算没有。</summary>
    private async Task AddUnassignedWarningAsync(List<ImportOutcome> outcomes, IReadOnlyDictionary<string, Guid> employeeIds, DateOnly? from, DateOnly? to,
        IReadOnlyCollection<PunchSnapshotRow>? snapshots = null)
    {
        if (employeeIds.Count == 0 || from == null || to == null) return;
        var assigned = (await _assignments.GetListByEmployeesInRangeAsync(employeeIds.Values.Distinct().ToList(), from.Value, to.Value)).Select(a => a.EmployeeId).ToHashSet();
        var mappedAccounts = await AccountsWithMappedRuleAsync(snapshots);
        var unassigned = employeeIds.Where(kv => !assigned.Contains(kv.Value) && !mappedAccounts.Contains(kv.Key)).Select(kv => kv.Key).Order(StringComparer.Ordinal).ToList();
        if (unassigned.Count == 0) return;
        var shown = string.Join("、", unassigned.Take(20)) + (unassigned.Count > 20 ? " …" : "");
        outcomes.Add(new ImportOutcome(0, ImportAction.Warning, null, null, $"本批涉及员工中 {unassigned.Count} 人无考勤组分配，不会被排班与核算：{shown}"));
    }

    private async Task<HashSet<string>> AccountsWithMappedRuleAsync(IReadOnlyCollection<PunchSnapshotRow>? snapshots)
    {
        var named = snapshots?.Where(s => RuleNameKey.HasRuleName(s.RuleName)).ToList() ?? [];
        if (named.Count == 0) return new HashSet<string>(StringComparer.Ordinal);
        var mappings = await _ruleNameMatcher.LoadAsync();
        return named.Where(s => mappings.Resolve(s.RuleName, s.Date).Outcome == MappingOutcome.Mapped).Select(s => s.Account).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// 企微所属规则在快照当天的规则对应表里没有登记，那几天不会生成企微规则分配；导入完成时就提醒 HR 登记，不必等到月度巡检才发现。
    /// 登记为忽略是 HR 有意的，不提醒。
    /// </summary>
    private async Task AddUnknownRuleNameWarningAsync(List<ImportOutcome> outcomes, IReadOnlyCollection<PunchSnapshotRow> snapshots, IReadOnlyDictionary<string, Guid> employeeIds)
    {
        // 不在花名册的账号已经单独报过，行也跳过了，不再重复计入
        var named = snapshots.Where(s => employeeIds.ContainsKey(s.Account) && RuleNameKey.HasRuleName(s.RuleName)).ToList();
        if (named.Count == 0) return;
        var mappings = await _ruleNameMatcher.LoadAsync();
        var unknown = named.Where(s => mappings.Resolve(s.RuleName, s.Date).Outcome == MappingOutcome.Unregistered)
            .Select(s => s.Account).Distinct().Order(StringComparer.Ordinal).ToList();
        if (unknown.Count == 0) return;
        var shown = string.Join("、", unknown.Take(20)) + (unknown.Count > 20 ? " …" : "");
        outcomes.Add(new ImportOutcome(0, ImportAction.Warning, null, null, $"本批涉及员工中 {unknown.Count} 人的企微规则名在规则对应表里未登记，这几天不按企微规则分配考勤组，请登记对应：{shown}"));
    }

    /// <summary>企微导出里每天都带所属规则，逐日落成规则段后，排班巡检才能看出员工在周期中途换过考勤组；干跑不写。</summary>
    private async Task RecordRuleSpansAsync(Guid importBatchId, ImportBatchOrigin origin, IReadOnlyDictionary<string, Guid> employeeIds, IReadOnlyCollection<PunchSnapshotRow> snapshots, CancellationToken cancellationToken)
    {
        var byEmployee = new Dictionary<Guid, IReadOnlyCollection<(DateOnly Date, string RuleName)>>();
        var ruleIds = new Dictionary<(Guid EmployeeId, DateOnly Date), long>();
        foreach (var perAccount in snapshots.Where(s => RuleNameKey.HasRuleName(s.RuleName)).GroupBy(s => s.Account))
        {
            if (!employeeIds.TryGetValue(perAccount.Key, out var employeeId)) continue;
            byEmployee[employeeId] = perAccount.OrderBy(s => s.Date).Select(s => (s.Date, RuleName: s.RuleName!)).ToList();
            foreach (var s in perAccount.OrderBy(s => s.Date))
                if (s.RuleId is { } ruleId) ruleIds[(employeeId, s.Date)] = ruleId;
        }

        await _ruleSpans.RecordManyAsync(importBatchId, origin, byEmployee, cancellationToken, ruleIds);
    }

    /// <summary>
    /// 企微规则名指向的考勤组与当天实际生效的分配不是同一个，说明 HR 换了组却没补第二条分配，排班会一直按旧组算。
    /// 生效分配的解析与排班生成、周期巡检同一口径（<see cref="ScheduleGenerator.ResolveGroup"/>），不是「当天任一条分配等于观测组就算一致」。
    /// 来源为花名册时以企微为准、花名册的组名只作核对，其余来源则提示核对系统分配，两句话分开报，HR 才知道该改哪一边。
    /// 干跑也报：HR 正是在干跑阶段核对这批数据，等实跑完再发现就得回滚重来。
    /// 判定只看本批快照，不读已落库的规则段，免得上一批的历史把本批的结论带偏。
    /// </summary>
    private async Task AddRuleSwitchWarningAsync(List<ImportOutcome> outcomes, IReadOnlyDictionary<string, Guid> employeeIds,
        IReadOnlyCollection<PunchSnapshotRow> snapshots, DateOnly? from, DateOnly? to)
    {
        if (employeeIds.Count == 0 || snapshots.Count == 0) return;
        // 快照日不一定落在打卡区间内（当天只有规则快照没有打卡行），取并集才不会漏查那几天生效的分配
        var rangeFrom = snapshots.Min(s => s.Date); var rangeTo = snapshots.Max(s => s.Date);
        if (from is { } f && f < rangeFrom) rangeFrom = f;
        if (to is { } t && t > rangeTo) rangeTo = t;
        var mappings = await _ruleNameMatcher.LoadAsync();
        var defaultGroupId = await _horizon.GetDefaultGroupIdAsync();
        var groupsById = (await _groups.GetListAsync()).ToDictionary(g => g.Id);
        var assignments = (await _assignments.GetListByEmployeesInRangeAsync(employeeIds.Values.Distinct().ToList(), rangeFrom, rangeTo)).ToLookup(a => a.EmployeeId);
        var byAccount = snapshots.ToLookup(s => s.Account);

        var rosterMismatched = new List<string>();
        var otherMismatched = new List<string>();
        foreach (var (account, employeeId) in employeeIds)
        {
            var assigned = assignments[employeeId].ToList();
            var snapshotsForAccount = byAccount[account].ToList();
            if (snapshotsForAccount.Count == 0) continue;
            var winners = snapshotsForAccount
                .Select(s => (Snapshot: s, GroupId: mappings.Resolve(s.RuleName, s.Date).GroupId,
                    Winner: ScheduleGenerator.ResolveGroup(s.Date, assigned, defaultGroupId, groupsById)))
                .Where(x => x.GroupId != null && x.Winner is { } w && w.Group.Id != x.GroupId)   // 当天对应不到组的由 AddUnknownRuleNameWarningAsync 报，忽略的不报
                // 企微规则分配本身就由这批快照重建，此刻查到的还是旧对应留下的，拿它比只会误报
                .Where(x => x.Winner!.Value.Source != AssignmentSource.WeComRule)
                .ToList();
            if (winners.Count == 0) continue;
            if (winners.All(x => x.Winner!.Value.Source == AssignmentSource.Roster)) rosterMismatched.Add(account);
            else otherMismatched.Add(account);
        }

        // 与 AddUnassignedWarningAsync 同一套排序，HR 对照多条警告时账号顺序一致
        AddMismatchOutcome(outcomes, rosterMismatched, "本批涉及员工中 {0} 人的企微所属规则与花名册的考勤组不一致，以企微为准，请核对花名册：{1}");
        AddMismatchOutcome(outcomes, otherMismatched, "本批涉及员工中 {0} 人的企微所属规则与系统分配的考勤组不一致，请核对分配：{1}");
    }

    private static void AddMismatchOutcome(List<ImportOutcome> outcomes, List<string> accounts, string messageFormat)
    {
        if (accounts.Count == 0) return;
        accounts.Sort(StringComparer.Ordinal);
        var shown = string.Join("、", accounts.Take(20)) + (accounts.Count > 20 ? " …" : "");
        outcomes.Add(new ImportOutcome(0, ImportAction.Warning, null, null, string.Format(messageFormat, accounts.Count, shown)));
    }

    /// <summary>
    /// 按姓名自动绑定的账号单独列出，供 HR 核对有没有绑错人；HR 标记忽略的账号是有意不管的，不再提醒。
    /// 试运行不写绑定，这些账号的行在本报告里仍按未绑定跳过，要在同一条提示里说清楚，免得 HR 以为实跑也会跳过。
    /// </summary>
    private static void AddBindingWarnings(List<ImportOutcome> outcomes, DirectoryLookupResult directory, BindingOutcome binding, bool dryRun)
    {
        var bound = binding.Bound.Order(StringComparer.Ordinal).ToList();
        if (bound.Count > 0)
            outcomes.Add(new ImportOutcome(0, ImportAction.Warning, null, null, dryRun
                ? $"{bound.Count} 个账号将按姓名自动绑定：{Shown(bound)}；试运行不绑定，这些行在本报告中计为跳过"
                : $"{bound.Count} 个账号已按姓名自动绑定：{Shown(bound)}"));

        var boundSet = binding.Bound.ToHashSet(StringComparer.Ordinal);
        var unbound = directory.UnknownAccounts.Where(a => !binding.Ignored.Contains(a) && !boundSet.Contains(a)).ToList();
        if (unbound.Count > 0)
            outcomes.Add(new ImportOutcome(0, ImportAction.Warning, null, null,
                $"{unbound.Count} 个账号未绑定员工：{Shown(unbound)}；在【待绑定账号】里绑定后会自动补入"));
    }

    /// <summary>
    /// 本次按姓名自动绑定的账号，之前批次暂存的行补入各自的原批次——账号绑上之后不会再出现在待绑定清单里，这时不补，早先暂存的行就再没有入口补入。
    /// 本批这些账号的行已直接入库、没有暂存，补入只动更早的批次；导入器的去重规则无法看到本批未落库的行，因此先清除本文件涵盖的暂存行。
    /// </summary>
    private async Task ReplayAutoBoundAsync(BindingOutcome binding, DirectoryLookupResult directory)
    {
        foreach (var account in binding.Bound)
            if (directory.EmployeeIdsByAccount.TryGetValue(account, out var employeeId))
                await _replayer.ReplayAsync(account, employeeId);
    }

    /// <summary>HR 忽略的账号是有意不管的，它的行单独计为「账号已忽略」，不混进工作台提醒的未绑定跳过数。</summary>
    private static List<ImportOutcome> WithIgnoredSkips(IEnumerable<ImportOutcome> outcomes, BindingOutcome binding)
        => outcomes.Select(o => o.SkipReason == ImportSkipReason.AccountNotBound && o.EmployeeExternalId != null && binding.Ignored.Contains(o.EmployeeExternalId)
                ? o with { SkipReason = ImportSkipReason.AccountIgnored, Message = "账号已忽略" }
                : o)
            .ToList();

    private static string Shown(IReadOnlyCollection<string> accounts)
        => string.Join("、", accounts.Take(20)) + (accounts.Count > 20 ? " …" : "");

    private static List<SeenAccount> SeenAccounts(IEnumerable<SourceRow> rows)
        => rows.GroupBy(r => r.Account, StringComparer.Ordinal)
            .Select(g => new SeenAccount(g.Key,
                g.Select(r => r.Name).OfType<string>().Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToList(),
                g.Min(r => r.From), g.Max(r => r.To)))
            .ToList();

    /// <summary>暂存行的业务去重键：与 RowNo 无关，同一业务事实无论出现在哪次导出的第几行都得出同一个键。
    /// 打卡按账号在场的分钟（与 <see cref="PunchImporter.Key"/> 同一口径），快照按日期，审批按外部编号——状态会变但编号不变。</summary>
    private static string DedupeKeyFor(object row) => row switch
    {
        PunchRow r => "p|" + r.LocalPunchTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        PunchSnapshotRow s => "s|" + s.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IApprovalRow a => "a|" + a.ExternalRecordId,
        _ => throw new ArgumentOutOfRangeException(nameof(row), row.GetType().Name)
    };

    private static int RowNoOf(object row) => row switch
    {
        PunchRow r => r.RowNo,
        IApprovalRow a => a.RowNo,
        _ => throw new ArgumentOutOfRangeException(nameof(row), row.GetType().Name)
    };

    /// <summary>
    /// 已绑定账号的行这次已经入库，同类暂存行里去重键出现在本文件的随之清掉；不在本文件的行（比如更早导出里的审批）留着，
    /// 不能按日期区间删——文件没含那一行不代表它已经入库。
    /// 要在补入自动绑定账号之前清：补入按数据库规划，看不见本批还没落库的插入，留着这些行会把同一事实再插一次。
    /// </summary>
    private async Task ClearStagedRowsInFileAsync(ImportKind kind, IReadOnlyCollection<SourceRow> rows, DirectoryLookupResult directory)
    {
        if (rows.Count == 0 || directory.EmployeeIdsByAccount.Count == 0) return;
        var fileKeys = rows.Select(r => (r.Account, r.DedupeKey)).ToHashSet();
        var imported = (await _pendingRows.GetListByAccountsAsync(kind, directory.EmployeeIdsByAccount.Keys.ToList()))
            .Where(r => fileKeys.Contains((r.Account, r.DedupeKey)))
            .ToList();
        if (imported.Count > 0) await _pendingRows.DeleteManyAsync(imported, autoSave: true);
    }

    /// <summary>
    /// 未绑定且未被忽略的账号，行暂存到本批，绑定后补入；同一去重键（<see cref="DedupeKeyFor"/>）的行不再重复暂存——
    /// 宽窗口导出反复重导、或改了行号的另一份导出，都不会把同一件事实再存一份。
    /// 打卡与快照留在最早暂存它的批次上，行内容不会再变；审批的状态会变，同一去重键的行换成最新载荷但批次不动，
    /// 这样回滚较晚的批次不会带走较早批次已经暂存、后来又被刷新载荷的行。
    /// 只暂存本批按「账号未绑定」跳过的行：审批在判账号之前先判重复编号、封账、旧导出，这些行已按别的原因计数，
    /// 绑定后也不该补入；规则快照不是导入结果行，照常暂存。
    /// </summary>
    private async Task StageUnboundRowsAsync(ImportBatch batch, IReadOnlyCollection<SourceRow> rows, IReadOnlyCollection<ImportOutcome> outcomes,
        DirectoryLookupResult directory, BindingOutcome binding)
    {
        if (rows.Count == 0) return;
        var unbound = directory.UnknownAccounts.Where(a => !binding.Ignored.Contains(a)).ToHashSet(StringComparer.Ordinal);
        if (unbound.Count == 0) return;
        var existingInDb = (await _pendingRows.GetListByAccountsAsync(batch.Kind, unbound)).ToDictionary(r => (r.Account, r.DedupeKey));
        // 本批新建、还没落库的行也要按去重键去重：同一批内两行撞了同一个键，第二行只在内存里刷新载荷，
        // 不能当成"已存在"去调用 UpdateAsync——那一行的插入语句还没执行，数据库里根本没有它
        var createdInThisRun = new Dictionary<(string Account, string DedupeKey), PendingAccountRow>();

        var notBound = outcomes.Where(o => o.SkipReason == ImportSkipReason.AccountNotBound).Select(o => (o.RowNo, o.EmployeeExternalId)).ToHashSet();
        var toInsert = new List<PendingAccountRow>();
        foreach (var row in rows.Where(r => unbound.Contains(r.Account) && (r.Row is PunchSnapshotRow || notBound.Contains((RowNoOf(r.Row), r.Account)))))
        {
            var key = (row.Account, row.DedupeKey);
            var payload = PendingRowCodec.Encode(row.Row);
            if (createdInThisRun.TryGetValue(key, out var justCreated))
            {
                if (batch.Kind != ImportKind.Punch) justCreated.UpdatePayload(row.From, payload);
                continue;
            }
            if (existingInDb.TryGetValue(key, out var current))
            {
                if (batch.Kind != ImportKind.Punch)
                {
                    current.UpdatePayload(row.From, payload);
                    await _pendingRows.UpdateAsync(current, autoSave: true);
                }
                continue;
            }
            var created = new PendingAccountRow(_guidGenerator.Create(), _currentTenant.Id, batch.Id, batch.Kind, row.Account, row.DedupeKey, row.From, payload);
            createdInThisRun[key] = created;
            toInsert.Add(created);
        }
        if (toInsert.Count > 0) await _pendingRows.InsertManyAsync(toInsert, autoSave: true);
    }
}

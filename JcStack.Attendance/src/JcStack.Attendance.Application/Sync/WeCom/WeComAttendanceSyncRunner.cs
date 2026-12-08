using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Volo.Abp.Settings;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Sync;

/// <summary>
/// 企微考勤同步本体：通讯录在册 → 打卡与规则快照（顺带按打卡接口判离职）→ 审批，接口数据统一交给导入流水线落库。
/// 定时任务、手动按钮、后台 job 都只是调用它的外壳。
/// </summary>
public class WeComAttendanceSyncRunner : ITransientDependency
{
    private const string AbandonedReason = "上次同步未正常结束（进程中断）";
    private const string LockBusyReason = "已有同步在跑，请稍后重试";
    private const int MaxPunchDays = 30;
    private const int MaxDayRuleDays = 30;

    private readonly WeComConnectionReader _connections;
    private readonly IWeComClient _client;
    private readonly AttendanceImportPipeline _pipeline;
    private readonly IEmployeeRepository _employees;
    private readonly IWeComMemberPresenceRepository _presences;
    private readonly ISyncRunRepository _runs;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IAbpDistributedLock _distributedLock;
    private readonly ISettingProvider _settingProvider;
    private readonly ISettingManager _settingManager;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly ICurrentTenant _currentTenant;
    private readonly IClock _clock;
    private readonly IGuidGenerator _guidGenerator;
    private readonly SyncFailureDescriber _failures;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly IMakeupRequestRepository _makeups;
    private readonly IClosedPeriodGuard _closedPeriods;
    private readonly RecalculationRunManager _recalculation;
    private readonly ICancellationTokenProvider _cancellationTokenProvider;
    private readonly WeComAccountBinder _binder;
    private readonly PendingRowReplayer _replayer;
    private readonly IUnboundAccountRepository _unboundAccounts;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IImportBatchRepository _batches;
    private readonly IAttendancePeriodRepository _periods;
    private readonly ApiPunchReconciler _apiPunches;
    private readonly WeComLeaveMarker _leaveMarker;
    private readonly IEmployeeRuleObservationRepository _observations;
    private readonly IWeComUnwrittenPunchRepository _unwrittenPunches;
    private readonly WeComApprovalFetcher _approvals;
    private readonly PeriodFreshnessChecker _freshness;

    public WeComAttendanceSyncRunner(WeComConnectionReader connections, IWeComClient client, AttendanceImportPipeline pipeline,
        IEmployeeRepository employees, IWeComMemberPresenceRepository presences, ISyncRunRepository runs,
        IUnitOfWorkManager unitOfWorkManager, IAbpDistributedLock distributedLock,
        ISettingProvider settingProvider, ISettingManager settingManager, ITenantTimeZoneProvider tenantTimeZone,
        ICurrentTenant currentTenant, IClock clock, IGuidGenerator guidGenerator, SyncFailureDescriber failures,
        ILeaveRequestRepository leaves, IOutingRequestRepository outings, IBusinessTripRequestRepository trips, IMakeupRequestRepository makeups,
        IClosedPeriodGuard closedPeriods, RecalculationRunManager recalculation, ICancellationTokenProvider cancellationTokenProvider,
        WeComAccountBinder binder, PendingRowReplayer replayer, IUnboundAccountRepository unboundAccounts, IEmployeeDayScheduleRepository schedules, IImportBatchRepository batches, IAttendancePeriodRepository periods, ApiPunchReconciler apiPunches, WeComLeaveMarker leaveMarker, IEmployeeRuleObservationRepository observations, IWeComUnwrittenPunchRepository unwrittenPunches, WeComApprovalFetcher approvals, PeriodFreshnessChecker freshness)
    {
        _connections = connections; _client = client; _pipeline = pipeline;
        _employees = employees; _presences = presences; _runs = runs;
        _unitOfWorkManager = unitOfWorkManager; _distributedLock = distributedLock;
        _settingProvider = settingProvider; _settingManager = settingManager; _tenantTimeZone = tenantTimeZone;
        _currentTenant = currentTenant; _clock = clock; _guidGenerator = guidGenerator; _failures = failures;
        _leaves = leaves; _outings = outings; _trips = trips; _makeups = makeups;
        _closedPeriods = closedPeriods; _recalculation = recalculation; _cancellationTokenProvider = cancellationTokenProvider;
        _binder = binder; _replayer = replayer; _unboundAccounts = unboundAccounts; _schedules = schedules; _batches = batches; _periods = periods; _apiPunches = apiPunches; _leaveMarker = leaveMarker; _observations = observations; _unwrittenPunches = unwrittenPunches; _approvals = approvals; _freshness = freshness;
    }

    /// <summary>同一租户同一时刻只允许一个企微同步。</summary>
    public static string LockName(Guid? tenantId) => $"wecom-attendance-sync:{tenantId?.ToString() ?? "host"}";

    /// <summary>在当前租户执行一次企微考勤同步；拿不到锁抛 SyncAlreadyRunning，连接未配置抛 WeComNotConfigured。</summary>
    /// <param name="employeeIds">只同步这些员工；null 为整体同步，只有整体同步才更新通讯录在册情况。</param>
    /// <param name="from">手动指定的起始日期（不早于 SyncFrom）；null 时从水位往前 1 天起。</param>
    /// <param name="to">手动指定的结束日期（含当天）；null 时到现在。</param>
    public virtual Task<SyncRun> RunAsync(SyncTrigger trigger, Guid? startedBy, IReadOnlyList<Guid>? employeeIds, DateOnly? from, DateOnly? to)
        => ExecuteAsync(trigger, startedBy, employeeIds, from, to);

    /// <summary>
    /// 同步一名员工的一段日子并固定重算这段；不更新通讯录在册情况，不推进水位。
    /// 没绑账号或企微查不到账号时运行记录失败并抛 WeComAccountNotInDirectory；能否同步、同步哪几天由 <see cref="EmployeeSyncEligibility"/> 先判定。
    /// </summary>
    /// <param name="from">同步范围起点，也是批次数据区间的起点。</param>
    /// <param name="to">同步范围终点，也是批次数据区间的终点：批次如实记到这天，即使没有打卡。</param>
    /// <param name="punchToUtc">打卡拉取的终点，可晚于 to 当天：月底夜班次日凌晨的下班卡也算本周期。</param>
    public virtual Task<SyncRun> RunForEmployeeAsync(Guid employeeId, DateOnly from, DateOnly to, DateTime punchToUtc, Guid? startedBy)
        => ExecuteAsync(SyncTrigger.Manual, startedBy, new[] { employeeId }, from, to, punchToUtc, to, employeeId);

    /// <summary>
    /// 执行一条排队中的整周期同步：拉花名册上绑了账号的人，再只重算这个周期。不推进水位。
    /// 拿不到锁时记录标失败并返回；记录已不是排队中时不请求企微，原样返回；同步过程失败时记录标失败并抛出。
    /// </summary>
    /// <param name="from">同步范围起点。</param>
    /// <param name="to">同步范围终点，不晚于今天。</param>
    /// <param name="periodFrom">周期起点，重算从这天起。</param>
    /// <param name="periodTo">周期终点，重算到这天。</param>
    /// <param name="approvalsOnly">只同步日子落在本周期的假勤，不拉通讯录在册、打卡与日报；本周期有新导入（含本次）才整周期重算。</param>
    public virtual async Task<SyncRun> RunForPeriodAsync(Guid runId, DateOnly from, DateOnly to, DateOnly periodFrom, DateOnly periodTo, bool approvalsOnly = false)
    {
        using var _ = _cancellationTokenProvider.Use(CancellationToken.None);
        await using var handle = await _distributedLock.TryAcquireAsync(LockName(_currentTenant.Id));
        if (handle is null)
        {
            // 作业重试时，持锁的可能正是这条记录自己的上一次执行，只有还在排队的才能判失败
            return await UpdateRunAsync(runId, run =>
            {
                if (run.Status == SyncRunStatus.Queued) run.Fail(_clock.Now, LockBusyReason);
            });
        }
        await FailAbandonedRunsAsync();

        var startedAt = _clock.Now;
        var started = false;
        var current = await UpdateRunAsync(runId, run =>
        {
            if (run.Status != SyncRunStatus.Queued) return;
            run.Start(startedAt);
            started = true;
        });
        if (!started) return current;

        return await FinishRunAsync(runId, async () =>
        {
            var connection = await _connections.ReadAsync() ?? throw new BusinessException(AttendanceErrorCodes.WeComNotConfigured);
            var tz = await _tenantTimeZone.GetAsync();
            var approvalWindow = WeComSyncWindow.ForPeriodApprovals(periodFrom, periodTo, await _connections.ReadApprovalMonthsAroundAsync(), connection.SyncFrom, startedAt, tz);
            // 只同步假勤时，提交时间照样按假勤范围列，写入只认日子与本周期有交集的单：别的周期由它自己的同步写，变化才归得到那个周期去重算
            if (approvalsOnly) approvalWindow = approvalWindow with { From = periodFrom, To = periodTo };
            var context = new SyncContext(connection, runId, startedAt, tz, null, from, to,
                await ReadWatermarkAsync(AttendanceSettings.WeComPunchSyncedUntilUtc), await ReadWatermarkAsync(AttendanceSettings.WeComApprovalSyncedUntilUtc),
                CoveredTo: to, PeriodRange: (periodFrom, periodTo), ApprovalWindow: approvalWindow);
            return approvalsOnly ? await SyncPeriodApprovalsAsync(context, periodFrom, periodTo) : await SyncPeriodAsync(context, periodFrom, periodTo);
        });
    }

    private async Task<SyncRun> ExecuteAsync(SyncTrigger trigger, Guid? startedBy, IReadOnlyList<Guid>? employeeIds, DateOnly? from, DateOnly? to,
        DateTime? punchToUtc = null, DateOnly? coveredTo = null, Guid? scopeEmployeeId = null)
    {
        // 按人同步跑在请求里：客户端断开不能把运行记录卡在「运行中」，所以收尾的写入不理会请求取消
        using var _ = _cancellationTokenProvider.Use(CancellationToken.None);
        await using var handle = await _distributedLock.TryAcquireAsync(LockName(_currentTenant.Id));
        if (handle is null) throw new BusinessException(AttendanceErrorCodes.SyncAlreadyRunning);
        await FailAbandonedRunsAsync();

        var connection = await _connections.ReadAsync() ?? throw new BusinessException(AttendanceErrorCodes.WeComNotConfigured);
        var startedAt = _clock.Now;
        var runId = await StartRunAsync(trigger, startedBy, startedAt);
        return await FinishRunAsync(runId, async () =>
        {
            var context = new SyncContext(connection, runId, startedAt, await _tenantTimeZone.GetAsync(), employeeIds, from, to,
                await ReadWatermarkAsync(AttendanceSettings.WeComPunchSyncedUntilUtc), await ReadWatermarkAsync(AttendanceSettings.WeComApprovalSyncedUntilUtc),
                punchToUtc, coveredTo, scopeEmployeeId);
            return await SyncAsync(context);
        });
    }

    private async Task<SyncRun> FinishRunAsync(Guid runId, Func<Task<SyncOutcome>> sync)
    {
        SyncOutcome outcome;
        try
        {
            outcome = await sync();
        }
        catch (Exception ex)
        {
            var reason = await _failures.DescribeAsync(ex, "企微考勤同步失败");
            await UpdateRunAsync(runId, run => run.Fail(_clock.Now, reason));
            throw;
        }

        return await UpdateRunAsync(runId, run =>
        {
            foreach (var item in outcome.Items) run.AddItem(_guidGenerator.Create(), item);
            if (outcome.PeriodCounts is { } period) run.SetPeriodCounts(period.Covered, period.RosterActive);
            run.CompleteWeCom(_clock.Now, outcome.Counts);
        });
    }

    private sealed record SyncContext(WeComConnection Connection, Guid RunId, DateTime StartedAtUtc, TimeZoneInfo Tz,
        IReadOnlyList<Guid>? EmployeeIds, DateOnly? ManualFrom, DateOnly? ManualTo, DateTime? WatermarkUtc, DateTime? ApprovalWatermarkUtc,
        DateTime? PunchToUtc = null, DateOnly? CoveredTo = null, Guid? ScopeEmployeeId = null, (DateOnly From, DateOnly To)? PeriodRange = null, PeriodApprovalWindow? ApprovalWindow = null)
    {
        public bool WholeSync => EmployeeIds is null;
        /// <summary>只写给定账号的数据：按人同步，以及只认能对应到花名册的人的整周期同步。</summary>
        public bool LimitedToAccounts => !WholeSync || PeriodRange is not null;
        public bool ManualDates => ManualFrom is not null || ManualTo is not null;
        /// <summary>整体、不指定日期的同步才推进水位：按人或补拉一段日期都不代表「到此为止的数据都拉齐了」。</summary>
        public bool AdvancesWatermarks => WholeSync && !ManualDates;

        public DateTime PunchFromUtc => WeComSyncWindow.PunchFrom(WatermarkUtc, Connection.SyncFrom, ManualFrom, Tz);

        /// <summary>按人和整周期同步时批次的数据区间：记同步范围而不看实际拉到的数据，长期没打卡的人终点才会前进。</summary>
        public (DateOnly From, DateOnly To)? CoveredRange => ManualFrom is { } from && CoveredTo is { } to ? (from, to) : null;

        /// <summary>窗口终点：调用方指定了打卡终点时用它；手动指定 to 时为它次日的当地零点，否则为本次开始时刻。</summary>
        public DateTime ToUtc => PunchToUtc ?? (ManualTo is { } to ? LocalTime.ToUtc(to.AddDays(1), TimeSpan.Zero, Tz) : StartedAtUtc);
        public DateOnly ToDate => ManualTo ?? LocalTime.ToLocalDate(StartedAtUtc, Tz);
    }

    private sealed record SyncOutcome(WeComSyncCounts Counts, IReadOnlyList<SyncRunItemDraft> Items, (int Covered, int RosterActive)? PeriodCounts = null);
    private sealed record PunchStage(ImportRunResult? Result, int Created, int Staged, int RuleDays, IReadOnlyList<SyncRunItemDraft> Items, IReadOnlyList<(Guid EmployeeId, DateOnly Date)> Removed,
        IReadOnlySet<string> GoneAccounts, IReadOnlyList<Employee> Marked);
    private sealed record ApprovalStage(IReadOnlyList<ImportRunResult> Results, IReadOnlyList<SyncRunItemDraft> Items, IReadOnlyList<(DateOnly From, DateOnly To)> ChangedRanges,
        IReadOnlyList<(DateOnly From, DateOnly To)> AffectedRanges);

    /// <summary>企微审批的 record_type 与本系统的单子种类。</summary>
    private static readonly (int RecordType, ImportKind Kind, string Text)[] ApprovalKinds =
    {
        (1, ImportKind.Leave, "请假"), (2, ImportKind.Makeup, "补卡"), (3, ImportKind.BusinessTrip, "出差"), (4, ImportKind.Outing, "外出")
    };

    private async Task<SyncOutcome> SyncAsync(SyncContext context)
    {
        var members = await _client.GetMembersAsync(context.Connection);
        var (membersMissing, plausible) = context.WholeSync ? await RecordPresenceAsync(context, members) : (0, false);
        if (context.WholeSync) await RestoreLeaversAsync(context);

        var accounts = await ResolveAccountsAsync(context, members);
        // 过滤成空就往下走的话，运行记录会显示同步 0 条，看起来像成功
        if (context.ScopeEmployeeId is not null && accounts.Count == 0) throw new BusinessException(AttendanceErrorCodes.WeComAccountNotInDirectory);

        var punches = await SyncPunchesAsync(context, accounts, members, markLeavers: plausible);
        if (context.AdvancesWatermarks) await AdvanceWatermarkAsync(AttendanceSettings.WeComPunchSyncedUntilUtc, context.StartedAtUtc);

        var approvals = await SyncApprovalsAsync(context, Without(accounts, punches.GoneAccounts), members);
        if (context.AdvancesWatermarks) await AdvanceWatermarkAsync(AttendanceSettings.WeComApprovalSyncedUntilUtc, context.StartedAtUtc);
        var results = approvals.Results.Prepend(punches.Result).OfType<ImportRunResult>().ToList();
        var recalculationItems = await RecalculateAsync(context, results, approvals.ChangedRanges, punches.Removed);

        return new SyncOutcome(CountsOf(members.Count, membersMissing, punches, approvals), punches.Items.Concat(approvals.Items).Concat(recalculationItems).ToList());
    }

    private static WeComSyncCounts CountsOf(int members, int membersMissing, PunchStage punches, ApprovalStage approvals)
    {
        var approvalOutcomes = approvals.Results.SelectMany(r => r.Outcomes).ToList();
        return new WeComSyncCounts(members, membersMissing, punches.Created, punches.Staged, punches.RuleDays,
            ApprovalsCreated: approvalOutcomes.Count(o => o.Action == ImportAction.Created),
            ApprovalsUpdated: approvalOutcomes.Count(o => o.Action == ImportAction.Updated),
            ApprovalsRevoked: approvalOutcomes.Count(o => o.Action == ImportAction.Revoked),
            ApprovalsStaged: approvalOutcomes.Count(IsStaged));
    }

    private async Task<SyncOutcome> SyncPeriodAsync(SyncContext context, DateOnly periodFrom, DateOnly periodTo)
    {
        var (from, to) = (context.ManualFrom!.Value, context.ManualTo!.Value);
        var members = await _client.GetMembersAsync(context.Connection);
        var (membersMissing, plausible) = await RecordPresenceAsync(context, members);
        var unmatched = await BindMembersAsync(members, from, to);
        await RestoreLeaversAsync(context);
        var plan = await PlanPeriodAsync(context, members, from, to, periodTo);

        var accounts = plan.People.Covered.Select(c => c.Account).Distinct(StringComparer.Ordinal).ToList();
        var scoped = context with { PunchToUtc = plan.PunchToUtc };
        var punches = await SyncPunchesAsync(scoped, accounts, members, markLeavers: plausible);
        var approvals = await SyncApprovalsAsync(scoped, Without(accounts, punches.GoneAccounts), members);
        var recalculationItems = accounts.Count == 0
            ? Array.Empty<SyncRunItemDraft>()
            : await RecalculatePeriodAsync((periodFrom, periodTo));
        var otherPeriods = await OtherPeriodNoticesAsync((periodFrom, periodTo), approvals.AffectedRanges.Concat(punches.Removed.Select(x => (x.Date, x.Date))).ToList(), LocalTime.ToLocalDate(context.StartedAtUtc, context.Tz));

        var marked = punches.Marked.ToDictionary(e => e.Id);
        var gone = plan.People.Covered.Where(c => punches.GoneAccounts.Contains(c.Account)).Select(c => marked.GetValueOrDefault(c.Employee.Id, c.Employee)).ToList();
        var items = punches.Items.Concat(approvals.Items).Concat(recalculationItems).Concat(otherPeriods)
            .Concat(plan.People.NeedsFile.Concat(gone).Select(e => NeedsFileUpload(e, plan.FileEnd, to)))
            .Concat(unmatched)
            .ToList();
        return new SyncOutcome(CountsOf(members.Count, membersMissing, punches, approvals), items, (plan.People.Covered.Count - gone.Count, plan.RosterActive));
    }

    /// <summary>
    /// 已结束周期的定时同步：通讯录在册、绑定与离职判断由当月的同步负责，这里只取名单、同步假勤。
    /// 重算看本周期是否有晚于上次重算的导入：别的周期的同步或手动导入写进本周期的单，也要在这里补算。
    /// </summary>
    private async Task<SyncOutcome> SyncPeriodApprovalsAsync(SyncContext context, DateOnly periodFrom, DateOnly periodTo)
    {
        var (from, to) = (context.ManualFrom!.Value, context.ManualTo!.Value);
        var members = await _client.GetMembersAsync(context.Connection);
        var plan = await PlanPeriodAsync(context, members, from, to, periodTo);
        var accounts = plan.People.Covered.Select(c => c.Account).Distinct(StringComparer.Ordinal).ToList();
        var approvals = await SyncApprovalsAsync(context, accounts, members);
        var recalculationItems = await ImportedSinceLastRecalculationAsync(periodFrom)
            ? await RecalculatePeriodAsync((periodFrom, periodTo))
            : Array.Empty<SyncRunItemDraft>();
        var noPunches = new PunchStage(null, 0, 0, 0, Array.Empty<SyncRunItemDraft>(), Array.Empty<(Guid, DateOnly)>(), new HashSet<string>(), Array.Empty<Employee>());
        return new SyncOutcome(CountsOf(members.Count, 0, noPunches, approvals), approvals.Items.Concat(recalculationItems).ToList(),
            (plan.People.Covered.Count, plan.RosterActive));
    }

    private async Task<bool> ImportedSinceLastRecalculationAsync(DateOnly periodFrom)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        var period = await _periods.GetContainingAsync(periodFrom);
        var stale = period != null && (await _freshness.CheckAsync(period)).ImportedSinceLastRun;
        await uow.CompleteAsync();
        return stale;
    }

    /// <summary>把通讯录账号按姓名绑定，新绑上的账号补入暂存行；两步同一事务：绑上了却没补入的话，暂存行就再没有入口。</summary>
    /// <returns>绑不上的账号的提示；HR 已忽略的账号不提示。</returns>
    private async Task<IReadOnlyList<SyncRunItemDraft>> BindMembersAsync(IReadOnlyList<WeComMember> members, DateOnly from, DateOnly to)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var seen = members.Select(m => new SeenAccount(m.UserId, new[] { m.Name }, from, to)).ToList();
        var binding = await _binder.BindAsync(seen, dryRun: false);

        if (binding.Bound.Count > 0)
        {
            var bound = await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, binding.Bound, includeDetails: true);
            foreach (var employee in bound)
                if (employee.FindExternalId(ExternalIdProvider.WeCom) is { } account) await _replayer.ReplayAsync(account, employee.Id);
        }

        var items = new List<SyncRunItemDraft>();
        if (binding.Unbound.Count > 0)
        {
            var names = NamesOf(members);
            var rows = await _unboundAccounts.GetListByAccountsAsync(binding.Unbound);
            items.AddRange(rows.Select(r => AccountNotMatched(r, names.GetValueOrDefault(r.Account))));
        }
        await uow.CompleteAsync();
        return items;
    }

    private sealed record PeriodPlan(PeriodSyncPeople People, int RosterActive, DateOnly? FileEnd, DateTime PunchToUtc);

    /// <summary>绑定之后才能定名单：刚绑上的人要进覆盖，不能再被算成「需要上传 Excel」。</summary>
    private async Task<PeriodPlan> PlanPeriodAsync(SyncContext context, IReadOnlyList<WeComMember> members, DateOnly from, DateOnly to, DateOnly periodTo)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        var employees = await _employees.GetListAsync(includeDetails: true);
        var people = WeComPeriodSyncPlanner.SelectPeople(employees, members, from, to);
        var punchTo = await PeriodPunchToAsync(context, people, to, periodTo);
        var fileEnd = await _batches.GetUploadedPunchDataEndAsync();
        await uow.CompleteAsync();
        return new PeriodPlan(people, employees.Count(e => e.IsActiveOn(to)), fileEnd, punchTo);
    }

    /// <summary>周期最后一天的夜班在次日凌晨才下班，那张下班卡也算本周期，所以终点放宽到覆盖的人最后一天排班窗口结束的最大值；
    /// 但不早于次日零点：下个周期从零点拉起，窗口之后、零点之前的卡不在这里拉就再也拉不到。
    /// 周期被今天截断时后面的日子还没发生，直接取当前时刻。</summary>
    private async Task<DateTime> PeriodPunchToAsync(SyncContext context, PeriodSyncPeople people, DateOnly to, DateOnly periodTo)
    {
        var now = context.StartedAtUtc;
        if (to < periodTo) return now;
        var schedules = await _schedules.GetListByEmployeesAsync(people.Covered.Select(c => c.Employee.Id).ToList(), to, to);
        var end = LocalTime.ToUtc(to.AddDays(1), TimeSpan.Zero, context.Tz);
        if (schedules.Max(s => (DateTime?)s.WindowEndUtc) is { } window && window > end) end = window;
        return end < now ? end : now;
    }

    /// <summary>文件打卡已到同步范围终点或离职日期时，要核算的日子有文件数据，不能再说按旷工核算。</summary>
    private static SyncRunItemDraft NeedsFileUpload(Employee employee, DateOnly? fileEnd, DateOnly to)
    {
        var leave = employee.LeaveDate is { } date ? $"{(employee.IsLeaveInferred ? "暂定离职日期" : "离职日期")} {date:yyyy-MM-dd}" : "在职";
        var until = employee.LeaveDate is { } left && left < to ? left : to;
        var tail = fileEnd switch
        {
            { } end when end >= until => $"文件打卡已到 {end:yyyy-MM-dd}，这次同步范围内已有文件数据",
            { } end => $"文件打卡到 {end:yyyy-MM-dd}，之后的日子按旷工核算，导入 Excel 并重算后改正",
            _ => "没有导入过打卡文件，当前按旷工核算，导入 Excel 并重算后改正"
        };
        var account = employee.FindExternalId(ExternalIdProvider.WeCom);
        var reason = string.IsNullOrEmpty(account) ? "没有绑定企微账号，接口查不到他的打卡和假勤" : "企微打卡接口查不到此账号（301023）";
        var message = $"{employee.Name}（{leave}）{reason}；{tail}";
        return new SyncRunItemDraft(SyncRunItemType.NeedsFileUpload, null, employee.EmployeeNo, account, message, employee.Id);
    }

    private static SyncRunItemDraft AccountNotMatched(UnboundAccount row, string? name)
        => new(SyncRunItemType.AccountNotMatched, null, null, row.Account,
            $"通讯录里的 {name ?? row.Account} 对不上花名册：{ReasonText(row.Reason)}。这次没有拉取也没有保存他的数据，在【待绑定账号】绑定后再同步一次");

    private static string ReasonText(UnboundAccountReason reason) => reason switch
    {
        UnboundAccountReason.NotInRoster => "花名册里没有这个姓名",
        UnboundAccountReason.DuplicateNameInRoster => "花名册里有重名，分不清是谁",
        UnboundAccountReason.MultipleNamesForAccount => "这个账号对应过多个姓名",
        UnboundAccountReason.EmployeeBoundToOtherAccount => "同名员工已绑定其他账号",
        UnboundAccountReason.NoName => "没有姓名可用于匹配",
        UnboundAccountReason.UnboundByHr => "HR 解绑过这个账号，需要手动绑定",
        _ => "需要手动绑定"
    };

    private static bool IsStaged(ImportOutcome o) => o.Action == ImportAction.Skipped && o.SkipReason == ImportSkipReason.AccountNotBound;

    private static bool IsChange(ImportOutcome o) => o.Action is ImportAction.Created or ImportAction.Updated or ImportAction.Revoked;

    /// <summary>
    /// 更新通讯录在册情况，并给新不见、绑定了员工的账号记「离职当天数据可能不全」。
    /// 记录项与在册情况同一事务写入：「不见」只在第一次发现时报，两者分开提交的话，后面步骤失败就会把这条提醒永远丢掉。
    /// 通讯录人数异常减少时只记一项、不动在册情况，同步照常往下走：让整次同步失败的话，真有大批离职时就再也同步不了。
    /// </summary>
    /// <returns>新不见且绑定了员工的账号数，以及这份通讯录是否可信。</returns>
    private async Task<(int Missing, bool Plausible)> RecordPresenceAsync(SyncContext context, IReadOnlyList<WeComMember> members)
    {
        var now = context.StartedAtUtc;
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var known = await _presences.GetAllAsync();
        var current = members.Select(m => m.UserId).ToList();
        var plan = WeComPresencePlanner.Plan(known, current);
        if (!WeComPresencePlanner.IsPlausible(known, plan, current.Count))
        {
            await AddItemsAsync(context.RunId, new[] { MemberListSuspicious(current.Count, WeComPresencePlanner.PresentCount(known), plan.NewlyMissing.Count) });
            await uow.CompleteAsync();
            return (0, false);
        }

        var currentSet = new HashSet<string>(current, StringComparer.Ordinal);
        foreach (var presence in known)
        {
            if (currentSet.Contains(presence.Account)) presence.Seen(now);
            else presence.Missing(now);
        }
        if (known.Count > 0) await _presences.UpdateManyAsync(known);
        var inserted = plan.NewAccounts.Select(a => new WeComMemberPresence(_guidGenerator.Create(), _currentTenant.Id, a, now)).ToList();
        if (inserted.Count > 0) await _presences.InsertManyAsync(inserted);

        var deleted = await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, plan.NewlyMissing, includeDetails: true);
        await AddItemsAsync(context.RunId, deleted.Select(e => MemberDeleted(e, context)).OfType<SyncRunItemDraft>().ToList());

        await uow.CompleteAsync();
        return (deleted.Count, true);
    }

    /// <summary>单独查账号用的窗口：同步范围的最后一段，不晚于本次开始；范围为空时返回 null。</summary>
    private static (DateTime FromUtc, DateTime ToUtc)? ProbeWindow(SyncContext context)
    {
        var toUtc = context.ToUtc < context.StartedAtUtc ? context.ToUtc : context.StartedAtUtc;
        var segments = WeComSyncWindow.Split(context.PunchFromUtc, toUtc, MaxPunchDays);
        return segments.Count == 0 ? null : segments[^1];
    }

    private async Task<HashSet<string>> FindGoneAccountsAsync(SyncContext context, IReadOnlyList<string> accounts)
    {
        if (accounts.Count == 0 || ProbeWindow(context) is not { } window) return new HashSet<string>(StringComparer.Ordinal);
        return (await _client.FindGoneAccountsAsync(context.Connection, accounts, window.FromUtc, window.ToUtc)).ToHashSet(StringComparer.Ordinal);
    }

    private static IReadOnlyList<string> Without(IReadOnlyList<string> accounts, IReadOnlySet<string> gone)
        => gone.Count == 0 ? accounts : accounts.Where(a => !gone.Contains(a)).ToList();

    /// <summary>之前发现账号不在的人逐个再查：又查得到的撤销推断离职，本次照常拉他的卡。记录项与员工改动同一事务写入。</summary>
    private async Task RestoreLeaversAsync(SyncContext context)
    {
        if (ProbeWindow(context) is null) return;
        var from = LocalTime.ToLocalDate(context.PunchFromUtc, context.Tz);
        List<string> accounts;
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            accounts = AccountsOf((await _employees.GetListAsync(includeDetails: true))
                .Where(e => e.WeComGoneOn != null && (e.IsLeaveInferred || e.Status == EmployeeStatus.Active || e.IsEmployedDuring(from, context.ToDate))));
            await uow.CompleteAsync();
        }
        var back = Without(accounts, await FindGoneAccountsAsync(context, accounts));
        if (back.Count == 0) return;

        using var write = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        await AddItemsAsync(context.RunId, (await _leaveMarker.RestoreAsync(back)).Select(x => InferredLeaveItem(x.Employee,
            $"企微打卡接口又查得到 {x.Employee.Name} 的账号，已撤销推断的离职（原暂定离职日期 {x.InferredDate:yyyy-MM-dd}）")).ToList());
        await write.CompleteAsync();
    }

    /// <summary>一行都没返回的人逐个单查，返回查不到的账号；按人同步在拉取前已查过。</summary>
    private async Task<HashSet<string>> FindSilentGoneAccountsAsync(SyncContext context, IReadOnlyList<string> accounts, IReadOnlyList<WeComPunch> punches)
    {
        if (!context.WholeSync) return new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<Employee> employees;
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            employees = await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, accounts, includeDetails: true);
            await uow.CompleteAsync();
        }
        var returned = punches.Select(p => p.UserId).ToHashSet(StringComparer.Ordinal);
        var silent = WeComLeftPlanner.ToProbe(employees, returned);
        return await FindGoneAccountsAsync(context, AccountsOf(silent));
    }

    /// <summary>企微打卡接口查不到账号的在职员工标为推断离职。记录项与员工改动同一事务写入：标记之后的步骤失败，也要让 HR 看到谁被标了。</summary>
    private async Task<IReadOnlyList<Employee>> MarkLeaversAsync(SyncContext context, IReadOnlySet<string> goneAccounts)
    {
        if (goneAccounts.Count == 0) return Array.Empty<Employee>();
        var today = LocalTime.ToLocalDate(context.StartedAtUtc, context.Tz);
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var employees = await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, goneAccounts, includeDetails: true);
        var marked = await _leaveMarker.MarkAsync(WeComLeftPlanner.ToMark(employees, goneAccounts, today).Select(e => e.Id).ToList(), today);
        await AddItemsAsync(context.RunId, marked.Select(e => InferredLeaveItem(e,
            $"企微打卡接口查不到 {e.Name} 的账号（301023），按离职处理，暂定离职日期 {e.LeaveDate:yyyy-MM-dd}（发现当天），以花名册的离职日期为准，请核对")).ToList());
        await uow.CompleteAsync();
        return marked;
    }

    private static SyncRunItemDraft InferredLeaveItem(Employee employee, string message)
        => new(SyncRunItemType.InferredLeaveChanged, null, employee.EmployeeNo, employee.FindExternalId(ExternalIdProvider.WeCom), message, employee.Id);

    private async Task AddItemsAsync(Guid runId, IReadOnlyList<SyncRunItemDraft> items)
    {
        if (items.Count == 0) return;
        var run = await _runs.GetAsync(runId, includeDetails: true);
        foreach (var item in items) run.AddItem(_guidGenerator.Create(), item);
        await _runs.UpdateAsync(run);
    }

    private static SyncRunItemDraft MemberListSuspicious(int memberCount, int present, int vanished)
        => new(SyncRunItemType.MemberListSuspicious, null, null, null,
            $"企微通讯录本次返回 {memberCount} 人，上次在册的 {present} 人里有 {vanished} 人不见，可能是应用可见范围被改窄。" +
            "本次没有更新在册记录，没有报成员删除，也没有标离职；打卡与审批照常同步。请核对企微应用的可见范围，改回后用手动同步补拉这几天");

    private static SyncRunItemDraft? MemberDeleted(Employee employee, SyncContext context)
    {
        var days = WeComPresencePlanner.PossiblyIncompleteDays(employee, context.WatermarkUtc, context.StartedAtUtc, context.Tz);
        if (days.Count == 0) return null;

        var syncedAt = LocalTime.ToLocal(context.WatermarkUtc!.Value, context.Tz).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var dates = string.Join("、", days.Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        var message = $"企微打卡接口已查不到此账号。上次同步到 {syncedAt}，{dates} 的打卡可能不全；如需补齐，从企微后台导出这几天的打卡和之后审批通过的假勤，在【导入】上传";
        return new SyncRunItemDraft(SyncRunItemType.MemberDeleted, null, employee.EmployeeNo, employee.FindExternalId(ExternalIdProvider.WeCom), message, employee.Id);
    }

    /// <summary>
    /// 要请求的账号。整体同步是通讯录成员加上范围内任职的人绑定的账号，去掉已发现不在企微的；
    /// 按人同步取这些员工绑定的账号，单独查不到的去掉。
    /// </summary>
    private async Task<IReadOnlyList<string>> ResolveAccountsAsync(SyncContext context, IReadOnlyList<WeComMember> members)
    {
        List<Employee> employees;
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            employees = context.EmployeeIds is { } ids
                ? await _employees.GetListByIdsAsync(ids, includeDetails: true)
                : await _employees.GetListAsync(includeDetails: true);
            await uow.CompleteAsync();
        }
        if (context.EmployeeIds is not null)
        {
            var own = AccountsOf(employees);
            return Without(own, await FindGoneAccountsAsync(context, own));
        }

        var from = LocalTime.ToLocalDate(context.PunchFromUtc, context.Tz);
        var gone = AccountsOf(employees.Where(e => e.WeComGoneOn != null)).ToHashSet(StringComparer.Ordinal);
        var bound = AccountsOf(employees.Where(e => e.WeComGoneOn == null && e.IsEmployedDuring(from, context.ToDate)));
        return Without(members.Select(m => m.UserId).Concat(bound).Distinct(StringComparer.Ordinal).ToList(), gone);
    }

    private static List<string> AccountsOf(IEnumerable<Employee> employees)
        => employees.Select(e => e.FindExternalId(ExternalIdProvider.WeCom)).Where(a => !string.IsNullOrEmpty(a)).Select(a => a!)
            .Distinct(StringComparer.Ordinal).ToList();

    private async Task<PunchStage> SyncPunchesAsync(SyncContext context, IReadOnlyList<string> accounts, IReadOnlyList<WeComMember> members, bool markLeavers)
    {
        var fromUtc = context.PunchFromUtc;
        var toUtc = context.ToUtc;
        if (accounts.Count == 0 || fromUtc >= toUtc) return new PunchStage(null, 0, 0, 0, Array.Empty<SyncRunItemDraft>(), Array.Empty<(Guid, DateOnly)>(), new HashSet<string>(), Array.Empty<Employee>());

        var fromDate = LocalTime.ToLocalDate(fromUtc, context.Tz);
        var punches = new List<WeComPunch>();
        var dayRules = new List<WeComDayRule>();
        foreach (var chunk in WeComSyncWindow.Chunk(accounts))
        {
            foreach (var (segmentFrom, segmentTo) in WeComSyncWindow.Split(fromUtc, toUtc, MaxPunchDays))
                punches.AddRange(await _client.GetPunchesAsync(context.Connection, chunk, segmentFrom, segmentTo));
            foreach (var (segmentFrom, segmentTo) in WeComSyncWindow.SplitByLocalDays(fromDate.AddDays(-1), context.ToDate, MaxDayRuleDays, context.Tz))
                dayRules.AddRange(await _client.GetDayRulesAsync(context.Connection, chunk, segmentFrom, segmentTo));
        }

        var gone = await FindSilentGoneAccountsAsync(context, accounts, punches);

        var names = NamesOf(members);
        // 相邻两段在边界上会各返回一次同一条打卡、同一天日报；日报终点是闭区间，末段还会带出结束日次日；
        // 多查的前一天只用来判夜班的卡归属，这两头都不进规则快照
        var inRange = dayRules
            .Where(r => LocalTime.ToLocalDate(r.DateUtc, context.Tz) >= fromDate && LocalTime.ToLocalDate(r.DateUtc, context.Tz) <= context.ToDate)
            .DistinctBy(r => (r.UserId, r.DateUtc)).ToList();
        var observedDays = await ObservedReportDaysAsync(context, fromDate.AddDays(-1), dayRules);
        var selection = WeComPunchDayFilter.Select(punches.Distinct().ToList(), dayRules, observedDays, context.Tz);
        var parsed = WeComRowMapper.MapPunches(selection.Kept, inRange, names, context.Tz);

        var sourceName = $"企微接口 打卡 {fromDate:yyyy-MM-dd}～{context.ToDate:yyyy-MM-dd}";
        var result = await _pipeline.RunWithOutcomesAsync(new ImportPayload(ImportKind.Punch, sourceName, false, parsed,
            Origin: ImportBatchOrigin.Sync, SyncRunId: context.RunId, EmployeeId: context.ScopeEmployeeId, CoveredRange: context.CoveredRange));

        var marked = markLeavers ? await MarkLeaversAsync(context, gone) : Array.Empty<Employee>();
        // 账号没了的人企微什么都不返回，不能当成卡被删了
        var (removedItems, removed) = await ReconcileApiPunchesAsync(context, Without(accounts, gone), parsed, selection.Unreported, dayRules, observedDays, fromUtc, toUtc);

        return new PunchStage(result,
            Created: result.Outcomes.Count(o => o.Action == ImportAction.Created),
            Staged: result.Outcomes.Count(IsStaged),
            RuleDays: parsed.Snapshots.Count,
            Items: removedItems,
            Removed: removed,
            GoneAccounts: gone,
            Marked: marked);
    }

    private async Task<(IReadOnlyList<SyncRunItemDraft> Items, IReadOnlyList<(Guid EmployeeId, DateOnly Date)> Removed)> ReconcileApiPunchesAsync(
        SyncContext context, IReadOnlyList<string> accounts, PunchParseResult parsed, IReadOnlyList<WeComUnreportedDay> unreported,
        IReadOnlyList<WeComDayRule> dayRules, IReadOnlySet<DateOnly> observedDays, DateTime fromUtc, DateTime toUtc)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var employees = await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, accounts, includeDetails: true);
        var byAccount = employees.Where(e => e.FindExternalId(ExternalIdProvider.WeCom) != null)
            .GroupBy(e => e.FindExternalId(ExternalIdProvider.WeCom)!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var fromApi = parsed.Rows.Where(r => r.HasPunch && byAccount.ContainsKey(r.Account))
            .Select(r => (byAccount[r.Account].Id, WeComTimeParser.ToUtc(r.LocalPunchTime, context.Tz)))
            .ToHashSet();
        var withReports = dayRules.Where(r => byAccount.ContainsKey(r.UserId)).Select(r => byAccount[r.UserId].Id).ToHashSet();
        var plan = await _apiPunches.ReconcileAsync(employees.Select(e => e.Id).ToList(), fromApi, withReports, fromUtc, toUtc,
            observedDays, context.Tz);
        await ReplaceUnwrittenPunchesAsync(context, byAccount, unreported, fromUtc);
        await uow.CompleteAsync();

        var byId = employees.ToDictionary(e => e.Id);
        var items = plan.Removable
            .GroupBy(p => (p.EmployeeId, Date: LocalTime.ToLocalDate(p.PunchTimeUtc, context.Tz)))
            .OrderBy(g => g.Key.Date)
            .Select(g =>
            {
                var times = string.Join("、", g.OrderBy(p => p.PunchTimeUtc).Select(p => LocalTime.ToLocal(p.PunchTimeUtc, context.Tz).ToString("HH:mm", CultureInfo.InvariantCulture)));
                var employee = byId[g.Key.EmployeeId];
                return new SyncRunItemDraft(SyncRunItemType.ApiPunchRemoved, null, null, employee.FindExternalId(ExternalIdProvider.WeCom),
                    $"{employee.Name} {g.Key.Date:yyyy-MM-dd}：之前同步写入的 {g.Count()} 张卡（{times}）企微已不返回或日报没有这一天，已从核算移除", employee.Id);
            })
            .Concat(plan.NoReportEmployees.Select(id => new SyncRunItemDraft(SyncRunItemType.PunchDayNotInReport, null, null, byId[id].FindExternalId(ExternalIdProvider.WeCom),
                $"{byId[id].Name}：这次同步范围内企微日报一行都没有，之前同步写入、接口没再返回的卡先保留；请确认账号是否正常", id)))
            .ToList();
        return (items, plan.Removable.Select(p => (p.EmployeeId, LocalTime.ToLocalDate(p.PunchTimeUtc, context.Tz))).Distinct().ToList());
    }

    /// <summary>打卡表里的卡截到分钟，未写入的卡同样截断，两边才能按时刻对上。</summary>
    private static DateTime WholeMinute(DateTime t) => t.AddTicks(-(t.Ticks % TimeSpan.TicksPerMinute));

    /// <summary>这些人这些天、查询起点之后的未写入卡整体换成这次的；日报未出的日子也清旧行，那天的卡这次已写入核算。</summary>
    private async Task ReplaceUnwrittenPunchesAsync(SyncContext context, IReadOnlyDictionary<string, Employee> byAccount,
        IReadOnlyList<WeComUnreportedDay> unreported, DateTime fromUtc)
    {
        var closed = await _closedPeriods.GetClosedRangesAsync(LocalTime.ToLocalDate(fromUtc, context.Tz), context.ToDate);
        // 卡截到分钟，起点也截到分钟：起点那一分钟里的卡才不会漏存，也不会和旧行撞键
        var startUtc = WholeMinute(fromUtc);
        var dates = WeComUnwrittenPunchPlan.Dates(fromUtc, context.ToDate, closed, context.Tz).ToHashSet();
        var punches = unreported
            .Where(d => dates.Contains(d.Day) && byAccount.ContainsKey(d.UserId))
            .SelectMany(d => d.PunchesLocal.Select(local => (EmployeeId: byAccount[d.UserId].Id, Date: d.Day, Utc: LocalTime.ToUtc(WholeMinute(local), context.Tz))))
            .Where(p => p.Utc >= startUtc)
            .Distinct()
            .Select(p => new WeComUnwrittenPunch(_guidGenerator.Create(), _currentTenant.Id, p.EmployeeId, p.Date, p.Utc, context.RunId))
            .ToList();
        await _unwrittenPunches.ReplaceAsync(byAccount.Values.Select(e => e.Id).ToList(), dates, startUtc, punches);
    }

    /// <summary>
    /// 日报已生成的日子。整体和整周期同步只看本次查到的：接口这次对所有人都没返回某天，多半是日报未出或故障，以前存过也不判。
    /// 按人同步只查得到这些人自己的日报，另看库里别的员工的接口观测。
    /// </summary>
    private async Task<IReadOnlySet<DateOnly>> ObservedReportDaysAsync(SyncContext context, DateOnly from, IReadOnlyList<WeComDayRule> dayRules)
    {
        var days = dayRules.Select(r => LocalTime.ToLocalDate(r.DateUtc, context.Tz)).ToHashSet();
        if (context.PeriodRange is not null || context.EmployeeIds is not { } employeeIds) return days;

        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        days.UnionWith(await _observations.GetApiObservedDatesAsync(from, context.ToDate, employeeIds));
        await uow.CompleteAsync();
        return days;
    }

    private static Dictionary<string, string> NamesOf(IReadOnlyList<WeComMember> members)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var member in members) names.TryAdd(member.UserId, member.Name);
        return names;
    }

    /// <summary>
    /// 审批：列出提交时间落在列表窗口里的单号，加上库里提交更早、但状态还可能变的单号（已通过 / 审批中、日期在未封账周期内），逐个重查详情后按种类入库。
    /// 按人同步时只列这些人提交的单。
    /// </summary>
    private async Task<ApprovalStage> SyncApprovalsAsync(SyncContext context, IReadOnlyList<string> accounts, IReadOnlyList<WeComMember> members)
    {
        var window = context.ApprovalWindow;
        var fromUtc = window?.ListFromUtc ?? WeComSyncWindow.ApprovalFrom(context.ApprovalWatermarkUtc, context.Connection.SyncFrom, context.ManualFrom, context.StartedAtUtc, context.Tz);
        // 审批按提交时间列，手动指定了结束日也列到现在：范围结束后才补交的单（如月初补上月的假）也要拉到，再按日子筛
        var toUtc = window?.ListToUtc ?? context.StartedAtUtc;
        // 按人同步却没有可同步的账号：不能退化成「不限申请人」去列全公司的单；整周期同步没人可覆盖时列了也全被筛掉
        if (context.LimitedToAccounts && accounts.Count == 0) return new ApprovalStage(Array.Empty<ImportRunResult>(), Array.Empty<SyncRunItemDraft>(), Array.Empty<(DateOnly, DateOnly)>(), Array.Empty<(DateOnly, DateOnly)>());

        var recordTypes = new Dictionary<string, int>(StringComparer.Ordinal);
        IReadOnlyList<string?> creators = context.WholeSync ? new string?[] { null } : accounts;
        foreach (var (segmentFrom, segmentTo) in WeComSyncWindow.Split(fromUtc, toUtc, WeComSyncWindow.ApprovalLookbackDays))
            foreach (var (recordType, _, _) in ApprovalKinds)
                foreach (var creator in creators)
                    foreach (var spNo in await _client.ListApprovalNumbersAsync(context.Connection, segmentFrom, segmentTo, recordType, creator))
                        recordTypes.TryAdd(spNo, recordType);

        var rechecks = await GetRechecksAsync(context, fromUtc, recordTypes);
        // 申请人的账号已不在企微：单子接口拿不到，推断离职那一条已经告诉 HR，不再逐张报查不到
        // 整周期同步只认覆盖名单：不在名单里的人，已导入的单一律不动
        var present = accounts.ToHashSet(StringComparer.Ordinal);
        foreach (var spNo in rechecks.Where(r => r.Value.Account is not { } account || !present.Contains(account)).Select(r => r.Key).ToList())
            rechecks.Remove(spNo);
        foreach (var (spNo, recheck) in rechecks) recordTypes.TryAdd(spNo, recheck.RecordType);

        var found = new List<(int RecordType, WeComApproval Approval)>();
        var notFound = new List<SyncRunItemDraft>();
        foreach (var (spNo, recordType) in recordTypes)
        {
            var lookup = await _approvals.GetAsync(context.Connection, spNo, _cancellationTokenProvider.Token);
            if (lookup.Approval is { } approval) found.Add((recordType, approval));
            // 只有库里已有的单才值得提醒：库里的状态停在上次看到的样子，需要 HR 知道它可能已经变了
            else if (rechecks.TryGetValue(spNo, out var recheck)) notFound.Add(ApprovalNotFound(spNo, recheck, lookup));
        }

        // 按人同步只写这个人的单：列表接口按申请人过滤，这里再校验一次，不让别人的单写到他名下；
        // 整周期同步列的是全公司的单，对不上花名册的账号在这里就滤掉，不进暂存
        if (context.LimitedToAccounts) found.RemoveAll(f => !accounts.Contains(f.Approval.ApplicantUserId, StringComparer.Ordinal));

        var fields = ApprovalFieldMap.Parse(await _settingProvider.GetOrNullAsync(AttendanceSettings.WeComApprovalFields));
        var names = await ApprovalNamesAsync(members, found.Select(f => f.Approval));
        var rows = WeComRowMapper.MapApprovals(found, names, context.Tz, fields)
            .Within(Later(context.Connection.SyncFrom, window?.From ?? context.ManualFrom), window?.To ?? context.ManualTo);
        var fromDate = LocalTime.ToLocalDate(fromUtc, context.Tz);
        var toDate = window?.To ?? context.ToDate;
        var results = new List<ImportRunResult>();
        var changedRanges = new List<(DateOnly From, DateOnly To)>();
        foreach (var (_, kind, text) in ApprovalKinds)
        {
            ImportParseResultBase parsed = kind switch
            {
                ImportKind.Leave => rows.Leaves,
                ImportKind.Outing => rows.Outings,
                ImportKind.BusinessTrip => rows.Trips,
                _ => rows.Makeups
            };
            if (RowCount(parsed) == 0) continue;
            var result = await _pipeline.RunWithOutcomesAsync(new ImportPayload(kind, $"企微接口 {text} {fromDate:yyyy-MM-dd}～{toDate:yyyy-MM-dd}", false, parsed,
                Origin: ImportBatchOrigin.Sync, SyncRunId: context.RunId, EmployeeId: context.ScopeEmployeeId, CoveredRange: context.CoveredRange,
                RangeFollowsChanges: window is not null));
            results.Add(result);
            changedRanges.AddRange(ApprovalRowRange.OfChanged(parsed, result.Outcomes));
        }

        var items = await ReportedItemsAsync(context, SyncRunItemType.ApprovalNotFound, notFound);
        items.AddRange(await ReportedItemsAsync(context, SyncRunItemType.UnrecognizedApproval, rows.Unrecognized));
        return new ApprovalStage(results, items, changedRanges, results.SelectMany(r => r.AffectedRanges).ToList());
    }

    /// <summary>
    /// 审批意见与备注里的人名：审批人、抄送人、评论人可能已离职、不在通讯录里，这时用绑定了该账号的员工姓名；
    /// 仍找不到的由拼装文字时回落到账号。
    /// </summary>
    private async Task<Dictionary<string, string>> ApprovalNamesAsync(IReadOnlyList<WeComMember> members, IEnumerable<WeComApproval> approvals)
    {
        var names = NamesOf(members);
        var missing = approvals.Select(a => a.Extras).OfType<WeComApprovalExtras>()
            .SelectMany(e => e.Actions.Select(x => x.UserId).Concat(e.Notifyees).Concat(e.Comments.Select(c => c.UserId)))
            .Where(id => !string.IsNullOrEmpty(id) && !names.ContainsKey(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (missing.Count == 0) return names;

        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        var employees = await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, missing, includeDetails: true);
        await uow.CompleteAsync();
        foreach (var employee in employees)
            if (employee.FindExternalId(ExternalIdProvider.WeCom) is { } account) names.TryAdd(account, employee.Name);
        return names;
    }

    private static int RowCount(ImportParseResultBase parsed) => parsed switch
    {
        ApprovalParseResult<LeaveRow> p => p.Rows.Count,
        ApprovalParseResult<OutingRow> p => p.Rows.Count,
        ApprovalParseResult<BusinessTripRow> p => p.Rows.Count,
        ApprovalParseResult<MakeupRow> p => p.Rows.Count,
        _ => 0
    };

    private sealed record Recheck(int RecordType, RequestRecheckRef Request, string? Account);

    /// <summary>
    /// 不在列表窗口里、状态还可能变的库内单号；整段落在已封账周期里的不查，那里的数据导入时也会被跳过。
    /// 整周期同步的列表窗口有终点，提交更晚的单同样要查；日子落在假勤范围外的查了也写不进去，不查。
    /// </summary>
    private async Task<Dictionary<string, Recheck>> GetRechecksAsync(SyncContext context, DateTime listFromUtc, IReadOnlyDictionary<string, int> listed)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        var syncFrom = context.Connection.SyncFrom;
        var window = context.ApprovalWindow;
        var candidates = new List<(int RecordType, RequestRecheckRef Request)>();
        candidates.AddRange((await _leaves.GetRecheckCandidatesAsync(listFromUtc, syncFrom, context.EmployeeIds, window?.ListToUtc)).Select(r => (1, r)));
        candidates.AddRange((await _makeups.GetRecheckCandidatesAsync(listFromUtc, syncFrom, context.EmployeeIds, window?.ListToUtc)).Select(r => (2, r)));
        candidates.AddRange((await _trips.GetRecheckCandidatesAsync(listFromUtc, syncFrom, context.EmployeeIds, window?.ListToUtc)).Select(r => (3, r)));
        candidates.AddRange((await _outings.GetRecheckCandidatesAsync(listFromUtc, syncFrom, context.EmployeeIds, window?.ListToUtc)).Select(r => (4, r)));
        candidates.RemoveAll(c => listed.ContainsKey(c.Request.ExternalRecordId));
        if (window != null) candidates.RemoveAll(c => c.Request.DateTo < window.From || c.Request.DateFrom > window.To);
        if (candidates.Count == 0) return new Dictionary<string, Recheck>();

        var closed = (await _closedPeriods.GetClosedRangesAsync(candidates.Min(c => c.Request.DateFrom), candidates.Max(c => c.Request.DateTo))).MergeContiguous();
        candidates.RemoveAll(c => closed.Contains(c.Request.DateFrom, c.Request.DateTo) != null);
        var employees = await _employees.GetListByIdsAsync(candidates.Select(c => c.Request.EmployeeId).Distinct().ToList(), includeDetails: true);
        await uow.CompleteAsync();

        var accounts = employees.ToDictionary(e => e.Id, e => e.FindExternalId(ExternalIdProvider.WeCom));
        var rechecks = new Dictionary<string, Recheck>(StringComparer.Ordinal);
        foreach (var (recordType, request) in candidates)
            rechecks.TryAdd(request.ExternalRecordId, new Recheck(recordType, request, accounts.GetValueOrDefault(request.EmployeeId)));
        return rechecks;
    }

    private static SyncRunItemDraft ApprovalNotFound(string spNo, Recheck recheck, WeComApprovalLookup lookup)
    {
        var r = recheck.Request;
        var dates = r.DateFrom == r.DateTo ? $"{r.DateFrom:yyyy-MM-dd}" : $"{r.DateFrom:yyyy-MM-dd}～{r.DateTo:yyyy-MM-dd}";
        var message = $"审批单 {spNo}（{dates}）在企微按单号查不到（errcode {lookup.ErrCode}），申请人可能已被删除；系统里的状态保持不变，如需更正请从企微后台导出后在【导入】上传";
        return new SyncRunItemDraft(SyncRunItemType.ApprovalNotFound, null, null, recheck.Account, message, r.EmployeeId, ExternalKey: spNo);
    }

    /// <summary>整周期同步的结果要把这些情形列全：一张认不出的假单会让人被判旷工，不能因为以前运行记过就不再给 HR 看。其余同步只报新出现的。</summary>
    private Task<List<SyncRunItemDraft>> ReportedItemsAsync(SyncContext context, SyncRunItemType type, IReadOnlyList<SyncRunItemDraft> drafts)
    {
        if (context.PeriodRange is null) return OnlyNewKeysAsync(type, drafts);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Task.FromResult(drafts.Where(d => d.ExternalKey is null || seen.Add(d.ExternalKey)).ToList());
    }

    /// <summary>同一个单号只记一次：以往运行里已记过的键不再记，本次重复出现的也只留一条。</summary>
    private async Task<List<SyncRunItemDraft>> OnlyNewKeysAsync(SyncRunItemType type, IReadOnlyList<SyncRunItemDraft> drafts)
    {
        if (drafts.Count == 0) return new List<SyncRunItemDraft>();
        var keys = drafts.Select(d => d.ExternalKey).OfType<string>().ToList();
        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        var existing = await _runs.GetExistingItemKeysAsync(type, keys);
        await uow.CompleteAsync();
        return drafts.Where(d => d.ExternalKey is null || existing.Add(d.ExternalKey)).ToList();
    }

    /// <summary>
    /// 同步后发起重算，每段一个事务（结算锁随事务释放）：有新增、更新或撤销的员工按各自批次的日期区间算；
    /// 整体同步另外全员算本次打卡窗口那几天——缺勤的人没有任何变化，打卡窗口在上次同步之后才关闭的日子也一样，不补算就一直是「未核算」。
    /// 发起不了（封账或重算正在进行等）就记一项，周期照常显示「有新导入，需重算」，由 HR 手动重算。
    /// </summary>
    private async Task<IReadOnlyList<SyncRunItemDraft>> RecalculateAsync(SyncContext context, IReadOnlyList<ImportRunResult> results,
        IReadOnlyList<(DateOnly From, DateOnly To)> changedApprovalRanges, IReadOnlyList<(Guid EmployeeId, DateOnly Date)> removedPunches)
    {
        if (context.ScopeEmployeeId is { } employeeId && context.CoveredRange is { } covered)
            return await RecalculateEmployeeAsync(employeeId, covered, changedApprovalRanges, LocalTime.ToLocalDate(context.StartedAtUtc, context.Tz));

        var changed = results.Where(r => r.Batch.DataFrom.HasValue && r.Batch.DataTo.HasValue)
            .Select(r => (Accounts: r.Outcomes.Where(IsChange).Select(o => o.EmployeeExternalId).OfType<string>().Distinct(StringComparer.Ordinal).ToList(),
                From: r.Batch.DataFrom!.Value, To: r.Batch.DataTo!.Value))
            .Where(c => c.Accounts.Count > 0)
            .ToList();
        var everyone = EveryoneRange(context);
        if (changed.Count == 0 && removedPunches.Count == 0 && everyone is null) return Array.Empty<SyncRunItemDraft>();

        IReadOnlyList<RecalculationTarget> targets;
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            var accounts = changed.SelectMany(c => c.Accounts).Distinct(StringComparer.Ordinal).ToList();
            var employees = accounts.Count > 0
                ? await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, accounts, includeDetails: true)
                : new List<Employee>();
            var byAccount = employees.ToLookup(e => e.FindExternalId(ExternalIdProvider.WeCom) ?? "", e => e.Id, StringComparer.Ordinal);
            var changes = changed
                .Select(c => ((IReadOnlyCollection<Guid>)c.Accounts.SelectMany(a => byAccount[a]).Distinct().ToList(), c.From, c.To))
                .Where(c => c.Item1.Count > 0)
                // 移除的可能是前一天夜班的下班卡，前一天也要算
                .Concat(removedPunches.GroupBy(x => x.Date).Select(g => ((IReadOnlyCollection<Guid>)g.Select(x => x.EmployeeId).Distinct().ToList(), g.Key.AddDays(-1), g.Key)))
                .ToList();
            var ranges = changes.Select(c => (From: c.Item2, To: c.Item3)).ToList();
            if (everyone is { } all) ranges.Add(all);
            if (ranges.Count == 0) return Array.Empty<SyncRunItemDraft>();

            var closed = await _closedPeriods.GetClosedRangesAsync(ranges.Min(r => r.From), ranges.Max(r => r.To));
            targets = WeComSyncWindow.RecalculationTargets(changes, everyone, closed, AttendanceConsts.MaxRecalculationDays);
            await uow.CompleteAsync();
        }

        return await StartRecalculationsAsync(targets, fromEmployeeSync: false);
    }

    /// <summary>
    /// 按人同步不看有没有变化：数据终点前进后，新覆盖的日子要核算才有结果。已封账的日子不算；
    /// 本次变化的单子若跨出周期，周期外未封账的那几天也一起算，超过重算上限时只算周期并提示。
    /// </summary>
    private async Task<IReadOnlyList<SyncRunItemDraft>> RecalculateEmployeeAsync(Guid employeeId, (DateOnly From, DateOnly To) covered,
        IReadOnlyList<(DateOnly From, DateOnly To)> changedApprovalRanges, DateOnly today)
    {
        IReadOnlyList<RecalculationTarget> targets;
        EmployeeRecalculationPlan plan;
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            var closed = await _closedPeriods.GetClosedRangesAsync(changedApprovalRanges.Select(r => r.From).Append(covered.From).Min(), changedApprovalRanges.Select(r => r.To).Append(covered.To).Max());
            plan = EmployeeSyncRecalculation.PlanRange(covered.From, covered.To, changedApprovalRanges, today, closed, AttendanceConsts.MaxRecalculationDays);
            targets = WeComSyncWindow.RecalculationTargets(new[] { ((IReadOnlyCollection<Guid>)new[] { employeeId }, plan.From, plan.To) }, null, closed, AttendanceConsts.MaxRecalculationDays);
            await uow.CompleteAsync();
        }

        var items = (await StartRecalculationsAsync(targets, fromEmployeeSync: true)).ToList();
        items.AddRange(plan.NotCovered.Select(span => new SyncRunItemDraft(SyncRunItemType.RecalculationSkipped, null, null, null,
            $"{span.From:yyyy-MM-dd}～{span.To:yyyy-MM-dd} 有审批单变化，但与周期合并后超过 {AttendanceConsts.MaxRecalculationDays} 天的重算上限，这段没有重算；请手动重算该员工这段日子")));
        return items;
    }

    /// <summary>整周期同步全员只重算周期本身，已封账的日子除外。工作台显示几月就算几月：相邻月份其他人的数据没有变，一并全员重算会把那个月还没数据的人判成旷工。</summary>
    private async Task<IReadOnlyList<SyncRunItemDraft>> RecalculatePeriodAsync((DateOnly From, DateOnly To) period)
    {
        IReadOnlyList<RecalculationTarget> targets;
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            var closed = await _closedPeriods.GetClosedRangesAsync(period.From, period.To);
            targets = WeComSyncWindow.RecalculationTargets(Array.Empty<(IReadOnlyCollection<Guid>, DateOnly, DateOnly)>(), period, closed, AttendanceConsts.MaxRecalculationDays);
            await uow.CompleteAsync();
        }
        return await StartRecalculationsAsync(targets, fromEmployeeSync: false);
    }

    /// <summary>这次写入的单落到别的周期时告诉 HR 去哪个周期重算，每个周期一条；那个周期的工作台也会显示有新导入，需重算。</summary>
    private async Task<IReadOnlyList<SyncRunItemDraft>> OtherPeriodNoticesAsync((DateOnly From, DateOnly To) viewed, IReadOnlyList<(DateOnly From, DateOnly To)> changed, DateOnly today)
    {
        if (changed.Count == 0) return Array.Empty<SyncRunItemDraft>();
        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        var periods = await _periods.GetListAsync(changed.Min(c => c.From), changed.Max(c => c.To));
        await uow.CompleteAsync();
        return WeComSyncWindow.OtherPeriodsChanged(periods, changed, viewed, today)
            .Select(p => new SyncRunItemDraft(SyncRunItemType.OtherPeriodNeedsRecalculation, null, null, null,
                $"周期 {p.Code} 有假勤单变化，这次没有重算它，请到周期 {p.Code} 的工作台重算"))
            .ToList();
    }

    private async Task<IReadOnlyList<SyncRunItemDraft>> StartRecalculationsAsync(IReadOnlyList<RecalculationTarget> targets, bool fromEmployeeSync)
    {
        var items = new List<SyncRunItemDraft>();
        foreach (var target in targets)
        {
            try
            {
                using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
                await _recalculation.StartAsync(target.From, target.To, target.EmployeeIds, fromEmployeeSync);
                await uow.CompleteAsync();
            }
            catch (BusinessException ex)
            {
                var reason = await _failures.DescribeAsync(ex, "企微同步后发起重算失败");
                var advice = fromEmployeeSync ? "这个人还没重算，请稍后再点一次同步" : "周期会显示有新导入，需手动重算";
                items.Add(new SyncRunItemDraft(SyncRunItemType.RecalculationSkipped, null, null, null,
                    $"{target.From:yyyy-MM-dd}～{target.To:yyyy-MM-dd} 未能自动重算：{reason.TrimEnd('。')}。{advice}"));
            }
        }
        return items;
    }

    /// <summary>整体同步全员重算的日期：本次打卡窗口的本地日期，到今天为止；按人同步没有这一段。</summary>
    private static (DateOnly From, DateOnly To)? EveryoneRange(SyncContext context)
    {
        if (!context.WholeSync) return null;
        var from = LocalTime.ToLocalDate(context.PunchFromUtc, context.Tz);
        var today = LocalTime.ToLocalDate(context.StartedAtUtc, context.Tz);
        var to = context.ToDate < today ? context.ToDate : today;
        return from <= to ? (from, to) : null;
    }

    private async Task<DateTime?> ReadWatermarkAsync(string name)
    {
        var value = await _settingProvider.GetOrNullAsync(name);
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc)
            ? utc
            : null;
    }

    /// <summary>水位记本次运行的开始时刻而不是结束时刻：拉取期间新产生的数据下次还会被覆盖到。</summary>
    private async Task AdvanceWatermarkAsync(string name, DateTime startedAtUtc)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        await _settingManager.SetForCurrentTenantAsync(name, startedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        await uow.CompleteAsync();
    }

    /// <summary>没有同步在跑时，把进程中断留下的「运行中」记录收尾成失败；有同步在跑就什么都不动。</summary>
    public virtual async Task FailAbandonedRunsIfIdleAsync()
    {
        await using var handle = await _distributedLock.TryAcquireAsync(LockName(_currentTenant.Id));
        if (handle is not null) await FailAbandonedRunsAsync();
    }

    /// <summary>拿到锁就说明没有同步在跑：仍是运行中的记录是进程中断留下的，不收尾的话历史里会一直挂着一条「运行中」。</summary>
    private async Task FailAbandonedRunsAsync()
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var abandoned = await _runs.GetRunningListAsync(SyncSource.WeComAttendance, CancellationToken.None);
        if (abandoned.Count == 0) return;
        foreach (var run in abandoned) run.Fail(_clock.Now, AbandonedReason);
        await _runs.UpdateManyAsync(abandoned, cancellationToken: CancellationToken.None);
        await uow.CompleteAsync(CancellationToken.None);
    }

    /// <summary>运行记录先单独提交：同步要跑一阵子，同步页在运行中就要看得到这一条。</summary>
    private async Task<Guid> StartRunAsync(SyncTrigger trigger, Guid? startedBy, DateTime startedAtUtc)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var run = new SyncRun(_guidGenerator.Create(), _currentTenant.Id, SyncSource.WeComAttendance, trigger, SyncMode.Apply, startedBy, startedAtUtc);
        await _runs.InsertAsync(run, cancellationToken: CancellationToken.None);
        await uow.CompleteAsync(CancellationToken.None);
        return run.Id;
    }

    /// <summary>结果另开 UoW 写：同步过程中的某一步失败回滚了，失败原因也要留下。</summary>
    private async Task<SyncRun> UpdateRunAsync(Guid runId, Action<SyncRun> change)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var run = await _runs.GetAsync(runId, includeDetails: true, CancellationToken.None);
        change(run);
        await _runs.UpdateAsync(run, cancellationToken: CancellationToken.None);
        await uow.CompleteAsync(CancellationToken.None);
        return run;
    }

    private static DateOnly Later(DateOnly a, DateOnly? b) => b is { } d && d > a ? d : a;
}

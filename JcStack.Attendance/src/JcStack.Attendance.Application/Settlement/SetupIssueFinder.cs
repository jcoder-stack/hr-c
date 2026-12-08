using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.Logging;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.ChangeTracking;
using Volo.Abp.Timing;
using JcStack.Attendance.Sync;

namespace JcStack.Attendance.Settlement;

/// <summary>配置异常巡检：无分配、企微规则在对应表里未登记或登记为忽略、分配存在断档、有分配但未生成排班、有分配但排班解析被配置错误挡住、旧排班行已与当前配置不符、企微观测到的规则与分配的组不一致（含企微规则压过花名册时花名册的组不同）、规则冲突、离职无日期、离职后仍有打卡、花名册考勤组找不到、不在当月花名册、账号待处理而数据暂存、整期企微同步后通讯录与花名册对不上、推断离职待确认。</summary>
public class SetupIssueFinder : ITransientDependency
{
    private readonly IPunchRecordRepository _punches;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IEmployeeRuleSpanRepository _ruleSpans;
    private readonly IAssignmentRuleRepository _rules;
    private readonly IEmployeeTagRepository _tags;
    private readonly EmployeeTagMemberResolver _tagMembers;
    private readonly RuleNameMatcher _ruleNameMatcher;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly ScheduleHorizonManager _horizon;
    private readonly ScheduleManager _scheduleManager;
    private readonly IClosedPeriodGuard _closedPeriods;
    private readonly IImportBatchRepository _importBatches;
    private readonly IPendingAccountRowRepository _pendingRows;
    private readonly IUnboundAccountRepository _unboundAccounts;
    private readonly ISyncRunRepository _syncRuns;
    private readonly IWeComMemberPresenceRepository _presences;
    private readonly IClock _clock;
    private readonly ILogger<SetupIssueFinder> _logger;

    public SetupIssueFinder(IPunchRecordRepository punches, ILeaveRequestRepository leaves, IOutingRequestRepository outings, IBusinessTripRequestRepository trips,
        IEmployeeAssignmentRepository assignments, IEmployeeDayScheduleRepository schedules, IEmployeeRepository employees, IDepartmentRepository departments,
        IAttendanceGroupRepository groups, IEmployeeRuleSpanRepository ruleSpans, IAssignmentRuleRepository rules, IEmployeeTagRepository tags,
        EmployeeTagMemberResolver tagMembers, RuleNameMatcher ruleNameMatcher, ITenantTimeZoneProvider tenantTimeZone, ScheduleHorizonManager horizon,
        ScheduleManager scheduleManager, IClosedPeriodGuard closedPeriods, IImportBatchRepository importBatches, IPendingAccountRowRepository pendingRows,
        IUnboundAccountRepository unboundAccounts, ISyncRunRepository syncRuns, IWeComMemberPresenceRepository presences, IClock clock,
        ILogger<SetupIssueFinder> logger)
    {
        _punches = punches; _leaves = leaves; _outings = outings; _trips = trips; _assignments = assignments; _schedules = schedules;
        _employees = employees; _departments = departments; _groups = groups; _ruleSpans = ruleSpans; _rules = rules; _tags = tags; _tagMembers = tagMembers;
        _ruleNameMatcher = ruleNameMatcher; _tenantTimeZone = tenantTimeZone;
        _horizon = horizon; _scheduleManager = scheduleManager; _closedPeriods = closedPeriods; _importBatches = importBatches;
        _pendingRows = pendingRows; _unboundAccounts = unboundAccounts; _syncRuns = syncRuns; _presences = presences; _clock = clock; _logger = logger;
    }

    // 巡检只读、只产出 DTO：一个月全员会读进上万行排班与花名册，交给 EF 跟踪的话请求结束时 UoW 要对它们反复做 DetectChanges
    [DisableEntityChangeTracking]
    public virtual async Task<SetupIssueScan> FindAsync(AttendancePeriod period, SetupIssueType? type, IReadOnlyCollection<Guid>? employeeFilter)
    {
        var tz = await _tenantTimeZone.GetAsync();
        var fromUtc = LocalTime.ToUtc(period.DateFrom, TimeSpan.Zero, tz); var toUtc = LocalTime.ToUtc(period.DateTo.AddDays(1), TimeSpan.Zero, tz);
        // 候选集的六个来源都按 employeeFilter 下推：单人月历只关心一个人，全员扫一遍再取交集白扫了整张表
        var punchers = (await _punches.GetEmployeeIdsWithPunchesAsync(fromUtc, toUtc, employeeFilter)).ToHashSet();
        var requesters = (await _leaves.GetEmployeeIdsAsync(period.DateFrom, period.DateTo, employeeFilter)).Concat(await _outings.GetEmployeeIdsAsync(period.DateFrom, period.DateTo, employeeFilter)).Concat(await _trips.GetEmployeeIdsAsync(period.DateFrom, period.DateTo, employeeFilter)).ToHashSet();
        var scheduled = (await _schedules.GetEmployeeIdsWithScheduleAsync(period.DateFrom, period.DateTo, employeeFilter)).ToHashSet();
        // 当天没有任何有效分配、且配置的默认组那一行还在时，由默认组管辖（生成器 ResolveGroup、地平线窗口、巡检候选集三处同一口径，
        // 都不看组是否停用）——默认组配置时全部在职员工都是排班目标，没有算数分配的人（如刚入职还没排上分配）不进候选集就一行也报不出来
        var defaultGroupId = await _horizon.GetDefaultGroupIdAsync();
        var allGroups = await _groups.GetListAsync();
        var hasDefault = defaultGroupId.HasValue && allGroups.Any(g => g.Id == defaultGroupId.Value);
        // 已分配但因组被删等原因排不出班的员工，没有打卡/申请/排班行也要能被巡检到
        var assigned = (await _horizon.GetScheduledEmployeeIdsAsync(period.DateFrom, period.DateTo, defaultGroupId, employeeFilter)).ToHashSet();
        var days0 = Enumerable.Range(0, period.DateTo.DayNumber - period.DateFrom.DayNumber + 1).Select(i => period.DateFrom.AddDays(i)).ToList();
        // 员工来自花名册：本期在职却没有任何打卡、申请与排班的人，正是最需要被看见的配置缺口
        var roster = employeeFilter != null ? await _employees.GetListByIdsAsync(employeeFilter, includeDetails: true) : await _employees.GetListAsync(includeDetails: true);
        var employedIds = roster.Where(e => days0.Any(e.IsActiveOn)).Select(e => e.Id);
        var candidates = punchers.Union(requesters).Union(scheduled).Union(assigned).Union(employedIds).ToList();
        if (employeeFilter != null) candidates = candidates.Intersect(employeeFilter).ToList();
        var assignments = (await _assignments.GetListByEmployeesInRangeAsync(candidates, period.DateFrom, period.DateTo)).GroupBy(a => a.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());
        var scheduleRows = (await _schedules.GetListByEmployeesAsync(candidates, period.DateFrom, period.DateTo)).GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.Select(s => s.Date).ToHashSet());
        var employees = (await _employees.GetListByIdsAsync(candidates, includeDetails: true)).ToDictionary(e => e.Id);
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var mappings = await _ruleNameMatcher.LoadAsync();
        // 规则段是企微导出「所属规则」逐日合并出来的观测事实，分配是系统里的配置；两者对不上就是 HR 漏配了切换
        // 周期之前的段也要：两段之间与最后一段之后的日子由前一段延续，周期里哪天按哪条规则算要看到它之前的段
        var ruleSpans = (await _ruleSpans.GetListByEmployeesStartingByAsync(candidates, period.DateTo)).GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());
        var groupsById = allGroups.ToDictionary(g => g.Id);
        // 封账周期里的排班已经锁死改不了，报了也做不到；探针内部自行跳过封账日，这里保证另外两类信号口径一致，
        // 否则同一份数据三个信号有的报有的不报，HR 会把「静音的那类」读成「这类没问题」
        var closed = await _closedPeriods.GetClosedRangesAsync(period.DateFrom, period.DateTo);
        var days = Enumerable.Range(0, period.DateTo.DayNumber - period.DateFrom.DayNumber + 1).Select(i => period.DateFrom.AddDays(i)).Where(d => !closed.Covers(d)).ToList();

        // 冲突的员工被对账整个跳过，库里没有分配行可查，只能从规则现算：同一天落在同档、指向不同组的同类规则下就是冲突。
        // 规则数量少（几十条），成本在这个量级上可以接受；按其它类型过滤时不算。
        var conflicts = type is null or SetupIssueType.RuleConflict
            ? await LoadConflictInputsAsync(candidates, departments)
            : null;
        // 只有巡检花名册在册情况这两类才要知道周期内哪些自然月导过花名册；按其它类型过滤时不查
        var rosterMonths = type is null or SetupIssueType.RosterGroupUnmatched or SetupIssueType.NotInRoster
            ? await _importBatches.GetHrRosterMonthsAsync(RosterPresence.MonthOf(period.DateFrom), period.DateTo)
            : new List<DateOnly>();
        // 不在花名册要看那个自然月里有没有打卡：周期跨月时，上月离职的人上月的打卡不能让他在下个月被报
        var punchersByRosterMonth = new Dictionary<DateOnly, HashSet<Guid>>();
        foreach (var month in rosterMonths)
        {
            var from = month > period.DateFrom ? month : period.DateFrom;
            var monthEnd = month.AddMonths(1).AddDays(-1);
            var to = monthEnd < period.DateTo ? monthEnd : period.DateTo;
            if (from > to) continue;
            punchersByRosterMonth[month] = (await _punches.GetEmployeeIdsWithPunchesAsync(
                LocalTime.ToUtc(from, TimeSpan.Zero, tz), LocalTime.ToUtc(to.AddDays(1), TimeSpan.Zero, tz), employeeFilter)).ToHashSet();
        }

        var result = new List<SetupIssueDto>();
        foreach (var id in candidates)
        {
            if (!employees.TryGetValue(id, out var e)) continue;
            // 分配指向的组已被删也保留在 active 里：巡检要能继续诊断出「分配还在、组却没了导致排不出班」，
            // 不能因为组不见了就把这条分配当不存在处理，否则这类配置错误会连 UnknownRuleName/NoSchedule 都报不出来
            var active = assignments.GetValueOrDefault(id) ?? new();
            // 该不该有排班行看的是员工当天是否在职（与生成器同一个谓词），不是状态字段本身——填了离职日的员工离职日之前照常算，没填离职日的离职员工任何一天都不算。
            // 默认组兜底那一侧还要求状态为在职：地平线窗口就是这么筛生成目标的，状态已是离职的人没有分配就根本不会被生成，算成该有排班行只会报出永远修不掉的 NoSchedule
            var covered = days.Where(d => e.IsActiveOn(d) && ((hasDefault && e.Status == EmployeeStatus.Active) || active.Any(a => a.IsActiveOn(d)))).ToList();
            SetupIssueDto Row(SetupIssueType t) => new() { Type = t, EmployeeId = id, EmployeeNo = e.EmployeeNo, EmployeeName = e.Name, WeComAccount = e.FindExternalId(ExternalIdProvider.WeCom), DepartmentName = DepartmentPathText.Join(e, departments), ExternalGroupName = e.ExternalGroupName, HasPunches = punchers.Contains(id), HasRequests = requesters.Contains(id), Segments = 1 };
            // 冲突的人往往正因冲突而没有分配，要在「无分配」提前结束之前报
            if (conflicts != null) result.AddRange(RuleConflictRows(e, days, active, conflicts, Row));
            // 花名册在册情况与有没有分配、有没有默认组无关，也要在「无分配」提前结束之前报
            foreach (var month in rosterMonths)
            {
                var monthEnd = month.AddMonths(1).AddDays(-1);
                var inMonth = days.Where(d => d >= month && d <= monthEnd).ToList();
                if (inMonth.Count == 0) continue;
                var employed = inMonth.Where(e.IsActiveOn).ToList();
                if (RosterPresence.IsOnRoster(e, month))
                {
                    if (employed.Count == 0 || employed.Any(d => active.Any(a => a.Source == AssignmentSource.Roster && a.IsActiveOn(d)))) continue;
                    // 花名册组名登记为忽略是 HR 有意不按它分配，不是没对上
                    if (mappings.Resolve(RosterPresence.RawGroupName(e, month), month).Outcome == MappingOutcome.Ignored) continue;
                    var r = Row(SetupIssueType.RosterGroupUnmatched);
                    r.GapFrom = employed[0]; r.GapTo = employed[^1]; r.MissingDays = employed.Count;
                    r.RosterGroupName = RosterPresence.RawGroupName(e, month);
                    result.Add(r);
                }
                else if (employed.Count > 0 || (punchersByRosterMonth.TryGetValue(month, out var monthPunchers) && monthPunchers.Contains(id)))
                {
                    var r = Row(SetupIssueType.NotInRoster);
                    r.GapFrom = employed.Count > 0 ? employed[0] : inMonth[0];
                    r.GapTo = employed.Count > 0 ? employed[^1] : inMonth[^1];
                    r.MissingDays = employed.Count;
                    result.Add(r);
                }
            }
            var spans = ruleSpans.GetValueOrDefault(id) ?? new();
            // 规则名没对应上与有没有分配无关，常常正是没有分配的原因，要在「无分配」提前结束之前报
            result.AddRange(UnmappedRuleRows(e, spans, days, mappings, Row));
            if (active.Count == 0 && !hasDefault)
            {
                // 在职却没有任何分配、也没有默认组：排不出班也核算不了
                if (days.Any(e.IsActiveOn))
                {
                    var row = Row(SetupIssueType.NoAssignment);
                    row.ErrorCode = AttendanceErrorCodes.SetupNoAssignment;
                    result.Add(row);
                }
                continue;
            }
            // 有默认组兜底时，在职员工分配之间的日子由它管辖，不是断档；覆盖口径与上面一致
            var uncovered = days.Where(d => e.IsActiveOn(d) && !((hasDefault && e.Status == EmployeeStatus.Active) || active.Any(a => a.IsActiveOn(d)))).ToList();
            // 断档常常是分配调整留下的几段零散日子，混成一个 min/max 区间会把中间正常覆盖的日子也算成缺口
            foreach (var run in GroupContiguousRuns(uncovered))
            {
                var r = Row(SetupIssueType.AssignmentGap);
                r.GapFrom = run.From; r.GapTo = run.To; r.MissingDays = run.Count;
                result.Add(r);
            }
            foreach (var span in spans)
            {
                // 与排班生成同一个解析：花名册压过标签与部门，默认组兜底；比的是当天真正排班用的那一个组，
                // 不是「当天任一条分配等于观测组就算一致」——否则会漏掉「花名册说 A、另一条规则恰好也写了企微的 B」这种情况。
                // 当天对应不到组（未登记、忽略）时说不出「该分到哪个组」，交给上面的规则名行
                // 企微规则分配起始日以前按花名册定组是有意的，不算不一致
                var mismatched = days.Where(d => span.Covers(d) && e.IsActiveOn(d) && !(mappings.WeComRuleFrom > d))
                    .Select(d => (Day: d, Observed: mappings.Resolve(span.RuleName, d).GroupId, Winner: ScheduleGenerator.ResolveGroup(d, active, defaultGroupId, groupsById)))
                    .Where(x => x.Observed is { } observed && x.Winner is { } w && w.Group.Id != observed)
                    .Select(x => (x.Day, Group: x.Winner!.Value.Group.AsOf(x.Day), Source: x.Winner!.Value.Source))
                    .ToList();
                // 来源不同的日子分开成行：花名册来源与其他来源的处理动作不一样
                foreach (var bySource in mismatched.GroupBy(x => x.Source))
                foreach (var run in GroupContiguousRuns(bySource.Select(x => x.Day)))
                {
                    var r = Row(SetupIssueType.AssignmentRuleMismatch);
                    r.GapFrom = run.From; r.GapTo = run.To; r.MissingDays = run.Count; r.RuleName = span.RuleName;
                    r.AssignedSource = bySource.Key;
                    var names = bySource.Where(x => x.Day >= run.From && x.Day <= run.To).Select(x => x.Group.Name).Distinct().ToList();
                    r.AssignedGroupName = names.Count > 0 ? string.Join("、", names) : null;
                    result.Add(r);
                }
            }
            result.AddRange(RosterMismatchRows(e, spans, active, days, defaultGroupId, groupsById, Row));
            var rows = scheduleRows.GetValueOrDefault(id) ?? new();
            var missing = covered.Count(d => !rows.Contains(d));
            if (missing > 0) { var r = Row(SetupIssueType.NoSchedule); r.MissingDays = missing; result.Add(r); }
        }

        // 离职无日期与周期无关：这种人哪天都不算在职，不会进上面任何一类信号，只能从花名册直接挑出来
        if (type is null or SetupIssueType.LeftWithoutLeaveDate)
        {
            foreach (var e in roster.Where(e => e.Status == EmployeeStatus.Left && e.LeaveDate == null))
                result.Add(new SetupIssueDto
                {
                    Type = SetupIssueType.LeftWithoutLeaveDate, EmployeeId = e.Id, EmployeeNo = e.EmployeeNo, EmployeeName = e.Name, WeComAccount = e.FindExternalId(ExternalIdProvider.WeCom),
                    DepartmentName = DepartmentPathText.Join(e, departments), ExternalGroupName = e.ExternalGroupName,
                    HasPunches = punchers.Contains(e.Id), HasRequests = requesters.Contains(e.Id),
                    ErrorCode = AttendanceErrorCodes.SetupLeftWithoutLeaveDate, Segments = 1
                });
        }

        // 不在任何一段任职内、且在第一次离职之后的打卡都报：最终离职之后，以及离职空档里。离职人员可能已没有分配，不在候选循环里判断
        if (type is null or SetupIssueType.PunchAfterLeave)
        {
            static DateOnly? FirstLeave(Employee e) => e.Employments.FirstOrDefault(s => s.LeaveDate.HasValue)?.LeaveDate;
            var leftWithPunches = roster.Where(e => FirstLeave(e) is { } leave && leave < period.DateTo && punchers.Contains(e.Id)).ToDictionary(e => e.Id);
            if (leftWithPunches.Count > 0)
            {
                var latePunches = (await _punches.GetListByEmployeesAsync(leftWithPunches.Keys.ToList(), fromUtc, toUtc))
                    .Select(p => (p.EmployeeId, Day: LocalTime.ToLocalDate(p.PunchTimeUtc, tz)))
                    .Where(p => p.Day > FirstLeave(leftWithPunches[p.EmployeeId])!.Value
                                && !leftWithPunches[p.EmployeeId].IsActiveOn(p.Day) && !closed.Covers(p.Day))
                    .GroupBy(p => p.EmployeeId);
                foreach (var byEmployee in latePunches)
                {
                    var e = leftWithPunches[byEmployee.Key];
                    var dates = byEmployee.Select(p => p.Day).Distinct().ToList();
                    result.Add(new SetupIssueDto
                    {
                        Type = SetupIssueType.PunchAfterLeave, EmployeeId = e.Id, EmployeeNo = e.EmployeeNo, EmployeeName = e.Name, WeComAccount = e.FindExternalId(ExternalIdProvider.WeCom),
                        DepartmentName = DepartmentPathText.Join(e, departments), ExternalGroupName = e.ExternalGroupName,
                        HasPunches = true, HasRequests = requesters.Contains(e.Id),
                        GapFrom = dates.Min(), GapTo = dates.Max(), MissingDays = dates.Count, Segments = 1
                    });
                }
            }
        }

        // 有暂存行未处理的账号：数据卡在导入暂存区，账号本身还没绑定/忽略，报的是账号不是员工——单人视图或部门筛选看的是某个人，这类问题与具体的人无关，不报
        if (type is null or SetupIssueType.UnboundAccountSkipped && employeeFilter == null)
        {
            var pendingRanges = await _pendingRows.GetAccountsInRangeAsync(period.DateFrom, period.DateTo);
            if (pendingRanges.Count > 0)
            {
                var pendingByAccount = (await _unboundAccounts.GetListByAccountsAsync(pendingRanges.Select(r => r.Account).ToList()))
                    .Where(u => u.Status == UnboundAccountStatus.Pending).ToDictionary(u => u.Account);
                foreach (var range in pendingRanges)
                {
                    if (!pendingByAccount.TryGetValue(range.Account, out var unbound)) continue;
                    result.Add(new SetupIssueDto
                    {
                        Type = SetupIssueType.UnboundAccountSkipped, WeComAccount = range.Account, SeenNames = unbound.SeenNames.ToList(),
                        PendingRowCount = range.RowCount, GapFrom = range.FirstDate, GapTo = range.LastDate, Segments = 1
                    });
                }
            }
        }

        if ((type is null or SetupIssueType.LeaveToConfirm) && days.Count > 0)
            result.AddRange(roster.Where(e => IsLeaveToConfirm(e, period, scheduled)).Select(e => new SetupIssueDto
            {
                Type = SetupIssueType.LeaveToConfirm, EmployeeId = e.Id, EmployeeNo = e.EmployeeNo, EmployeeName = e.Name, WeComAccount = e.FindExternalId(ExternalIdProvider.WeCom),
                DepartmentName = DepartmentPathText.Join(e, departments), ExternalGroupName = e.ExternalGroupName,
                HasPunches = punchers.Contains(e.Id), HasRequests = requesters.Contains(e.Id), GapFrom = e.LeaveDate, GapTo = e.WeComGoneOn, Segments = 1
            }));
        if (type is null or SetupIssueType.RosterActiveNotInContacts or SetupIssueType.ContactNotOnRoster)
            result.AddRange(await FindWeComDifferencesAsync(period, type, employeeFilter, roster, tz, departments, punchers, requesters));

        // 生成器逐日解析失败会跳过那天、保留旧排班行，库里看不出异常；现算一遍是唯一能发现的办法。
        // 同一根因（员工 + 错误码 + 定位信息）折叠成一行——组级故障动辄坏几十上百天，逐段展开会把一处配置摊成一堆行，
        // 反而看不出病灶是同一个；Detail 进分组键是因为同错误码下不同定位信息（如不同班次 Id）本就是不同根因，不能合并。
        // 探针本身是全员逐日重解析，开销不小；按其他类型过滤时结果注定被下面的 Where 丢掉，不值得白付这一次。
        // 探针是诊断信号而非核心链路，它自身抛错不该拖垮其余三类信号——记警告后当作「本次没有该类信号」处理。
        var probeFailed = false;
        if (type is null or SetupIssueType.ScheduleBlocked or SetupIssueType.ScheduleStale)
        {
            List<ScheduleConfigurationIssue>? configIssues = null;
            try
            {
                configIssues = await _scheduleManager.ProbeConfigurationAsync(candidates, period.DateFrom, period.DateTo);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                probeFailed = true;
                _logger.LogWarning(ex, "Setup issue probe failed for period {Code}; ScheduleBlocked and ScheduleStale signals are omitted", period.Code);
            }

            if (configIssues is not null)
            {
                foreach (var group in configIssues.GroupBy(i => (i.EmployeeId, i.ErrorCode, i.Detail)))
                {
                    if (!employees.TryGetValue(group.Key.EmployeeId, out var e)) continue;
                    var runs = GroupContiguousRuns(group.Select(i => i.Date)).ToList();
                    result.Add(new SetupIssueDto
                    {
                        // 旧行还能解析、只是答案变了：重排即可，与「配置坏了解析不出来」不是一件事，分成两类 HR 才知道该做什么
                        Type = group.Key.ErrorCode == AttendanceErrorCodes.ScheduleStale ? SetupIssueType.ScheduleStale : SetupIssueType.ScheduleBlocked,
                        EmployeeId = group.Key.EmployeeId, EmployeeNo = e.EmployeeNo, EmployeeName = e.Name, WeComAccount = e.FindExternalId(ExternalIdProvider.WeCom),
                        DepartmentName = DepartmentPathText.Join(e, departments), ExternalGroupName = e.ExternalGroupName,
                        HasPunches = punchers.Contains(group.Key.EmployeeId), HasRequests = requesters.Contains(group.Key.EmployeeId),
                        ErrorCode = group.Key.ErrorCode, Detail = group.Key.Detail, GapFrom = runs[0].From, GapTo = runs[^1].To,
                        MissingDays = runs.Sum(r => r.Count), Segments = runs.Count
                    });
                }
            }
        }

        var items = (type.HasValue ? result.Where(r => r.Type == type.Value) : result).OrderBy(r => r.Type).ThenBy(r => r.EmployeeName).ThenBy(r => r.WeComAccount).ToList();
        return new SetupIssueScan(items, probeFailed);
    }

    /// <summary>推断的离职落在本期，或本期还有他的排班日（发现得晚，之前没卡的日子都判了旷工）。</summary>
    private static bool IsLeaveToConfirm(Employee employee, AttendancePeriod period, IReadOnlySet<Guid> scheduled)
        => employee.IsLeaveInferred
            && (Within(period, employee.LeaveDate) || Within(period, employee.WeComGoneOn) || scheduled.Contains(employee.Id));

    private static bool Within(AttendancePeriod period, DateOnly? date) => date >= period.DateFrom && date <= period.DateTo;

    /// <summary>通讯录与花名册的差异只在该周期做过整期企微同步后才有意义：没同步过时通讯录在册记录不全，比对出的全是假差异，连表都不读。</summary>
    private async Task<List<SetupIssueDto>> FindWeComDifferencesAsync(AttendancePeriod period, SetupIssueType? type, IReadOnlyCollection<Guid>? employeeFilter,
        IReadOnlyList<Employee> roster, TimeZoneInfo tz, IReadOnlyDictionary<Guid, Department> departments, HashSet<Guid> punchers, HashSet<Guid> requesters)
    {
        var rows = new List<SetupIssueDto>();
        if (!await _syncRuns.AnySucceededForPeriodAsync(period.Code)) return rows;

        var presences = await _presences.GetAllAsync();
        // 通讯录里的账号与具体的人无关，按人筛选时只看被选中的员工那一类；此时也不必去读待处理账号
        var wantContacts = employeeFilter == null && type is null or SetupIssueType.ContactNotOnRoster;
        var bound = roster.Select(e => e.FindExternalId(ExternalIdProvider.WeCom)).Where(a => a != null).ToHashSet(StringComparer.Ordinal);
        var unboundRecords = new Dictionary<string, UnboundAccount>(StringComparer.Ordinal);
        if (wantContacts)
        {
            var candidates = presences.Select(p => p.Account).Where(a => !bound.Contains(a)).ToList();
            if (candidates.Count > 0)
                foreach (var u in await _unboundAccounts.GetListByAccountsAsync(candidates)) unboundRecords[u.Account] = u;
        }
        var ignored = unboundRecords.Values.Where(u => u.Status == UnboundAccountStatus.Ignored).Select(u => u.Account).ToHashSet(StringComparer.Ordinal);
        var today = LocalTime.ToLocalDate(_clock.Now.ToUniversalTime(), tz);
        var diff = WeComRosterComparison.Compare(roster, presences, ignored, period.DateFrom, period.DateTo, today, tz);

        SetupIssueDto Row(SetupIssueType t, Employee e) => new()
        {
            Type = t, EmployeeId = e.Id, EmployeeNo = e.EmployeeNo, EmployeeName = e.Name, WeComAccount = e.FindExternalId(ExternalIdProvider.WeCom),
            DepartmentName = DepartmentPathText.Join(e, departments), ExternalGroupName = e.ExternalGroupName,
            HasPunches = punchers.Contains(e.Id), HasRequests = requesters.Contains(e.Id), Segments = 1
        };
        if (type is null or SetupIssueType.RosterActiveNotInContacts)
            rows.AddRange(diff.RosterActiveNotInContacts.Where(e => !e.IsLeaveInferred).Select(e => Row(SetupIssueType.RosterActiveNotInContacts, e)));
        if (wantContacts)
            foreach (var (account, employee) in diff.ContactNotOnRoster)
            {
                if (employee is { IsLeaveInferred: true }) continue;
                if (employee != null) { rows.Add(Row(SetupIssueType.ContactNotOnRoster, employee)); continue; }
                rows.Add(new SetupIssueDto
                {
                    Type = SetupIssueType.ContactNotOnRoster, WeComAccount = account,
                    SeenNames = unboundRecords.TryGetValue(account, out var u) ? u.SeenNames.ToList() : new List<string>(), Segments = 1
                });
            }
        return rows;
    }

    /// <summary>现算规则冲突要用的全部输入：每人命中的标签规则、全部部门规则、部门树与规则的可读名。</summary>
    private sealed record ConflictInputs(Dictionary<Guid, List<AssignmentRule>> TagRulesByEmployee, List<AssignmentRule> DepartmentRules,
        DepartmentAncestry Tree, ConflictingRuleNames Names);

    private async Task<ConflictInputs> LoadConflictInputsAsync(IReadOnlyCollection<Guid> candidates, IReadOnlyDictionary<Guid, Department> departments)
    {
        var tagRules = await ResolveTagCoverageAsync(candidates);
        var departmentRules = await _rules.GetDepartmentRulesAsync();
        var names = await ConflictingRuleNames.LoadAsync(tagRules.Values.SelectMany(x => x).Concat(departmentRules).DistinctBy(r => r.Id),
            _tags, _departments, _groups, departments);
        return new ConflictInputs(tagRules, departmentRules, new DepartmentAncestry(departments.Values), names);
    }

    /// <summary>标签规则与部门规则各自现算，分别成行：两类互不裁决（标签规则整体压过部门规则），混在一行会让人以为是它俩在冲突。</summary>
    private static IEnumerable<SetupIssueDto> RuleConflictRows(Employee e, IReadOnlyList<DateOnly> days, IReadOnlyList<EmployeeAssignment> assignments,
        ConflictInputs inputs, Func<SetupIssueType, SetupIssueDto> row)
    {
        var activeDays = days.Where(e.IsActiveOn).ToList();
        // 上层来源已经定下归属的日子，这一层的冲突不影响排班，报出来 HR 也无从下手：
        // 手工、企微规则与花名册压过全部规则，标签规则分配压过部门规则
        bool DecidedBy(DateOnly d, params AssignmentSource[] sources) => assignments.Any(a => sources.Contains(a.Source) && a.IsActiveOn(d));
        var tagDays = activeDays.Where(d => !DecidedBy(d, AssignmentSource.Manual, AssignmentSource.WeComRule, AssignmentSource.Roster)).ToList();
        var departmentDays = activeDays.Where(d => !DecidedBy(d, AssignmentSource.Manual, AssignmentSource.WeComRule, AssignmentSource.Roster, AssignmentSource.TagRule)).ToList();
        var tagRules = inputs.TagRulesByEmployee.GetValueOrDefault(e.Id) ?? new List<AssignmentRule>();
        var departmentIds = e.DepartmentIdsInOrder();
        var departmentRules = inputs.DepartmentRules
            .Where(x => !x.ExcludedEmployeeIds.Contains(e.Id) && inputs.Tree.Covers(x, departmentIds)).ToList();

        // 只有最高档的规则参与判定：更低档的已经让位，把它们算进来会报出一个 HR 已经解决掉的冲突
        IReadOnlyList<AssignmentRule>? TagConflictOn(DateOnly d)
        {
            var top = TopBand(tagRules.Where(x => IsActiveOn(x, d)).ToList());
            return top.Select(x => x.AttendanceGroupId).Distinct().Count() > 1 ? top : null;
        }

        IReadOnlyList<AssignmentRule>? DepartmentConflictOn(DateOnly d)
        {
            var resolution = DepartmentRuleArbiter.Resolve(departmentRules.Where(x => IsActiveOn(x, d)), inputs.Tree.IsStrictlyMoreSpecific);
            return resolution.IsConflicted ? resolution.Conflicting : null;
        }

        var rows = new List<SetupIssueDto>();
        if (tagRules.Count > 1) rows.AddRange(ConflictRuns(tagDays, TagConflictOn, inputs.Names, row));
        if (departmentRules.Count > 1) rows.AddRange(ConflictRuns(departmentDays, DepartmentConflictOn, inputs.Names, row));
        return rows;
    }

    /// <summary>逐日求出僵持的规则，按连续日期段各成一行，行里列出该段涉及的每一条规则。</summary>
    private static IEnumerable<SetupIssueDto> ConflictRuns(IReadOnlyList<DateOnly> days, Func<DateOnly, IReadOnlyList<AssignmentRule>?> conflictingOn,
        ConflictingRuleNames names, Func<SetupIssueType, SetupIssueDto> row)
    {
        var conflicting = days.Select(d => (Day: d, Rules: conflictingOn(d))).Where(x => x.Rules != null).ToList();
        foreach (var run in GroupContiguousRuns(conflicting.Select(x => x.Day)))
        {
            var rules = conflicting.Where(x => x.Day >= run.From && x.Day <= run.To).SelectMany(x => x.Rules!)
                .DistinctBy(x => x.Id).Select(x => names.Describe(x, on: run.To)).OrderByDescending(x => x.Priority).ToList();
            var r = row(SetupIssueType.RuleConflict);
            r.GapFrom = run.From; r.GapTo = run.To; r.MissingDays = run.Count;
            r.ConflictingRules = rules;
            r.RuleName = string.Join("、", rules.Select(x => x.TargetName).Where(n => n != null).Distinct());
            r.AssignedGroupName = string.Join("、", rules.Select(x => x.AttendanceGroupName).Where(n => n != null).Distinct());
            yield return r;
        }
    }

    private static bool IsActiveOn(AssignmentRule rule, DateOnly date)
        => date >= rule.EffectiveDate && (rule.ExpiryDate == null || date <= rule.ExpiryDate);

    /// <summary>同一天命中的规则里优先级最高的那一档。</summary>
    private static List<AssignmentRule> TopBand(List<AssignmentRule> hit)
    {
        if (hit.Count == 0) return hit;
        var top = hit.Max(c => c.Priority);
        return hit.Where(c => c.Priority == top).ToList();
    }

    /// <summary>把标签规则按覆盖到的员工摊开。只看在用标签：停用的标签不覆盖任何人，拿它报冲突会让 HR 去改一条本就不生效的规则。</summary>
    private async Task<Dictionary<Guid, List<AssignmentRule>>> ResolveTagCoverageAsync(IReadOnlyCollection<Guid> candidates)
    {
        var result = new Dictionary<Guid, List<AssignmentRule>>();
        var rules = (await _rules.GetTagRulesAsync()).Where(r => r.TagId.HasValue).ToList();
        if (rules.Count == 0) return result;

        var tags = (await _tags.GetListByIdsAsync(rules.Select(r => r.TagId!.Value).Distinct().ToList()))
            .Where(t => t.IsActive).ToDictionary(t => t.Id);
        var membersByTag = await _tagMembers.ResolveManyAsync(tags.Keys.ToList());
        var wanted = candidates.ToHashSet();

        foreach (var rule in rules)
        {
            if (!tags.TryGetValue(rule.TagId!.Value, out var tag)) continue;
            foreach (var employee in membersByTag.GetValueOrDefault(tag.Id) ?? new())
            {
                if (!wanted.Contains(employee.Id) || rule.ExcludedEmployeeIds.Contains(employee.Id)) continue;
                if (!result.TryGetValue(employee.Id, out var list)) result[employee.Id] = list = new List<AssignmentRule>();
                list.Add(rule);
            }
        }
        return result;
    }

    /// <summary>规则段铺到的日子里对应表当天没有登记、或登记为忽略的，按段、按结果各自聚成连续日期行；忽略是 HR 有意的登记，只提示。
    /// 铺法与企微规则分配的生成同一口径：两段之间的日子由前一段延续，最后一段向后开放。</summary>
    private static IEnumerable<SetupIssueDto> UnmappedRuleRows(Employee e, List<EmployeeRuleSpan> spans, List<DateOnly> days,
        RuleGroupMappingSet mappings, Func<SetupIssueType, SetupIssueDto> row)
    {
        foreach (var span in RuleSpanCoverage.Of(spans, mappings))
        {
            var unmapped = days.Where(d => d >= span.From && (span.To == null || d <= span.To) && e.IsActiveOn(d))
                .Select(d => (Day: d, mappings.Resolve(span.RuleName, d).Outcome))
                .Where(x => x.Outcome != MappingOutcome.Mapped);
            foreach (var byOutcome in unmapped.GroupBy(x => x.Outcome))
            foreach (var run in GroupContiguousRuns(byOutcome.Select(x => x.Day)))
            {
                var ignored = byOutcome.Key == MappingOutcome.Ignored;
                var r = row(ignored ? SetupIssueType.IgnoredRuleName : SetupIssueType.UnknownRuleName);
                r.GapFrom = run.From; r.GapTo = run.To; r.MissingDays = run.Count; r.RuleName = span.RuleName;
                if (ignored) r.ErrorCode = AttendanceErrorCodes.SetupIgnoredRuleName;
                yield return r;
            }
        }
    }

    /// <summary>
    /// 企微规则分配压过花名册的日子，花名册写的组与实际用组不同：以企微为准，花名册的组名只作核对，报出来让 HR 核对花名册。
    /// 规则名取当天所在的规则段；两段之间没有观测的日子由前一段延续，与企微规则分配的生成同一口径。
    /// </summary>
    private static IEnumerable<SetupIssueDto> RosterMismatchRows(Employee e, List<EmployeeRuleSpan> spans, List<EmployeeAssignment> active, List<DateOnly> days,
        Guid? defaultGroupId, IReadOnlyDictionary<Guid, AttendanceGroup> groupsById, Func<SetupIssueType, SetupIssueDto> row)
    {
        var differing = days.Where(e.IsActiveOn)
            .Select(d => (Day: d, Winner: ScheduleGenerator.ResolveGroup(d, active, defaultGroupId, groupsById),
                Roster: ScheduleGenerator.PickBySource(active.Where(a => a.Source == AssignmentSource.Roster && a.IsActiveOn(d)).ToList())))
            .Where(x => x.Winner is { Source: AssignmentSource.WeComRule } w && x.Roster != null && x.Roster.AttendanceGroupId != w.Group.Id)
            .ToList();
        foreach (var run in GroupContiguousRuns(differing.Select(x => x.Day)))
        {
            var inRun = differing.Where(x => x.Day >= run.From && x.Day <= run.To).ToList();
            var r = row(SetupIssueType.AssignmentRuleMismatch);
            r.GapFrom = run.From; r.GapTo = run.To; r.MissingDays = run.Count;
            r.AssignedSource = AssignmentSource.Roster;
            var ruleNames = inRun.Select(x => spans.Where(s => s.DateFrom <= x.Day).MaxBy(s => s.DateFrom)?.RuleName).OfType<string>().Distinct().ToList();
            r.RuleName = ruleNames.Count > 0 ? string.Join("、", ruleNames) : null;
            var groupNames = inRun.Select(x => groupsById.GetValueOrDefault(x.Roster!.AttendanceGroupId)?.AsOf(x.Day).Name).OfType<string>().Distinct().ToList();
            r.AssignedGroupName = groupNames.Count > 0 ? string.Join("、", groupNames) : null;
            yield return r;
        }
    }

    /// <summary>把一堆日期按连续区段切开，每段各自的首末日与天数。同一段内的日子在日历上首尾相接，
    /// 段与段之间至少断开一天——避免非连续的问题日被压成一个横跨中间大片正常日子的虚假区间。</summary>
    private static IEnumerable<(DateOnly From, DateOnly To, int Count)> GroupContiguousRuns(IEnumerable<DateOnly> dates)
    {
        var sorted = dates.Distinct().OrderBy(d => d).ToList();
        var runStart = 0;
        for (var i = 1; i <= sorted.Count; i++)
        {
            if (i == sorted.Count || sorted[i].DayNumber != sorted[i - 1].DayNumber + 1)
            {
                yield return (sorted[runStart], sorted[i - 1], i - runStart);
                runStart = i;
            }
        }
    }
}

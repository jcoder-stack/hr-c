using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Timing;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Schedule;

public class AssignmentRuleExpander : DomainService
{
    private readonly IAssignmentRuleRepository _ruleRepository;
    private readonly IEmployeeAssignmentRepository _assignmentRepository;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IDepartmentRepository _departmentRepository;
    private readonly IEmployeeTagMemberRepository _tagMemberRepository;
    private readonly EmployeeTagMemberResolver _tagMembers;
    private readonly AssignmentManager _assignmentManager;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IClosedPeriodGuard _closedPeriods;

    public AssignmentRuleExpander(IAssignmentRuleRepository ruleRepository, IEmployeeAssignmentRepository assignmentRepository, IEmployeeRepository employeeRepository,
        IDepartmentRepository departmentRepository, IEmployeeTagMemberRepository tagMemberRepository, EmployeeTagMemberResolver tagMembers,
        AssignmentManager assignmentManager, ITenantTimeZoneProvider tenantTimeZone, IClosedPeriodGuard closedPeriods)
    {
        _ruleRepository = ruleRepository;
        _assignmentRepository = assignmentRepository;
        _employeeRepository = employeeRepository;
        _departmentRepository = departmentRepository;
        _tagMemberRepository = tagMemberRepository;
        _tagMembers = tagMembers;
        _assignmentManager = assignmentManager;
        _tenantTimeZone = tenantTimeZone;
        _closedPeriods = closedPeriods;
    }

    /// <summary>
    /// 把规则对账为逐人分配：让本规则名下今天及以后的分配与规则的考勤组、失效日一致，已过去的日子一律不改写。
    /// 同类规则同时覆盖一个人时先比优先级；部门规则同档再只在同一条上下级线上比具体，
    /// 仍裁不出（同档、指向不同组）的人跳过并报冲突。手工分配不碰。
    /// </summary>
    public virtual async Task<ExpansionOutcome> ExpandAsync(AssignmentRule rule, DateOnly? asOf = null)
        => await ApplyAsync(await PlanAsync(rule, asOf));

    /// <summary>算出这条规则会改动哪些分配，不落库。规则可以是尚未入库的草稿，用于保存前预览。</summary>
    public virtual async Task<ExpansionPlan> PlanAsync(AssignmentRule rule, DateOnly? asOf = null)
        => await PlanAsync(rule, membership: null, asOf);

    /// <summary>同上，但按 <paramref name="membership"/> 指定的标签把库里的成员换成假设的那一份，用于「标签成员会怎么变」的预览。
    /// 命中的两处解析（本规则的成员、与其它标签规则的重叠）都要走同一份覆盖，否则同一个标签在一次规划里会有两份成员。</summary>
    public virtual async Task<ExpansionPlan> PlanAsync(AssignmentRule rule, TagMembershipOverride? membership, DateOnly? asOf = null)
        => await PlanAsync(rule, membership, ruleOverride: null, asOf);

    /// <summary>同上，但额外接受一份「假设规则」<paramref name="ruleOverride"/>：读取其它规则的优先级/组别时，
    /// 遇到与它同 Id 的规则一律换成它，而不是库里的原值。供「提升某规则优先级」的预览使用——
    /// 不这样做，对方规则的对账仍会读到库里未提升的原值，算出来的冲突与让位会自相矛盾。真实执行路径一律传 null，行为不变。
    /// <paramref name="backfillFrom"/> 见 <see cref="AssignmentRulePlanner.Plan"/>；只有规则日期对账 worker 传，用来补回它漏跑的日子。</summary>
    public virtual Task<ExpansionPlan> PlanAsync(AssignmentRule rule, TagMembershipOverride? membership, AssignmentRule? ruleOverride, DateOnly? asOf = null, DateOnly? backfillFrom = null)
        => PlanAsync(rule, membership, new RuleHypothesis(ruleOverride, null), asOf, backfillFrom, newcomers: null);

    private async Task<ExpansionPlan> PlanAsync(AssignmentRule rule, TagMembershipOverride? membership, RuleHypothesis hypothesis, DateOnly? asOf, DateOnly? backfillFrom,
        NewcomerSnapshot? newcomers)
    {
        var today = asOf ?? LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var defaultStart = today > rule.EffectiveDate ? today : rule.EffectiveDate;
        var scope = await ResolveScopeAsync(rule, membership);
        var members = scope.Where(e => AssignmentRulePlanner.IsMember(rule, e)).ToList();
        var memberIds = members.Select(e => e.Id).ToList();
        var existing = await _assignmentRepository.GetListByRuleAsync(rule.Id);

        // 只和同类规则的分配较劲：同类之间按优先级（部门规则再按同一条线上的具体程度）裁出谁管，裁不出的报冲突。
        // 跨类不互相撤销——两条分配并存，由 ScheduleGenerator.ResolveGroup 按优先级择一，
        // 这样撤掉标签规则时部门规则那条还在，人不会掉到没有分配。
        var source = rule.IsTagTarget ? AssignmentSource.TagRule : AssignmentSource.DepartmentRule;
        var othersByEmployee = (await _assignmentRepository.GetListByEmployeesInRangeAsync(memberIds, defaultStart, rule.ExpiryDate ?? DateOnly.MaxValue))
            .Where(a => a.Source == source && a.RuleId != rule.Id)
            .ToLookup(a => a.EmployeeId);
        var allAssignments = await _assignmentRepository.GetListByEmployeesInRangeAsync(memberIds, DateOnly.MinValue, DateOnly.MaxValue);
        var withHistory = allAssignments.Where(a => a.EffectiveDate < today).Select(a => a.EmployeeId).ToHashSet();
        bool IsNewcomer(Employee e) => newcomers != null && newcomers.Scope.Contains(e.Id)
            ? newcomers.Newcomers.Contains(e.Id)
            : e.FirstHireDate.HasValue && !withHistory.Contains(e.Id);

        var overlap = rule.IsTagTarget
            ? await AnalyseTagOverlapAsync(rule, members, today, membership, hypothesis)
            : await AnalyseDepartmentOverlapAsync(rule, members, today, hypothesis);

        var moreSpecific = new Dictionary<Guid, bool>();
        if (rule.IsTagTarget)
        {
            // 让位给优先级更高的规则；同档指向同一个组时也让位——结果一样，再建一行只是重复，
            // 而两条同档规则互相撤销会在每次对账间来回翻
            var byRule = (await GetTagRulesAsync(hypothesis)).ToDictionary(r => r.Id);
            // 对手的这条存量分配若正属于 membership 假设覆盖的那个标签，它还压不压本规则要看假设后的成员——
            // 不然移除标签成员的预览会被这条尚未真正关掉的存量分配拦住，算不出接回的规则
            var overriddenMemberIds = membership?.Members.Select(e => e.Id).ToHashSet();
            foreach (var other in othersByEmployee.SelectMany(g => g))
                moreSpecific[other.Id] = other.RuleId is { } otherRuleId && byRule.TryGetValue(otherRuleId, out var otherRule)
                    && (overriddenMemberIds == null || otherRule.TagId != membership!.TagId || overriddenMemberIds.Contains(other.EmployeeId))
                    && (otherRule.Priority > rule.Priority
                        || (otherRule.Priority == rule.Priority && otherRule.AttendanceGroupId == rule.AttendanceGroupId));
        }

        var backfill = await ResolveBackfillAsync(rule, members, today, backfillFrom, IsNewcomer, allAssignments, membership, hypothesis);

        // 部门规则的让位全部由重叠分析给出（从截止日起当非成员），截止日之前的成员都归本规则管，其它部门规则的存量分配一律接手
        var plan = AssignmentRulePlanner.Plan(rule, today, scope, existing, othersByEmployee,
            other => moreSpecific.GetValueOrDefault(other.Id), overlap.Cutoffs.GetValueOrDefault,
            id => backfill.TryGetValue(id, out var spans) ? spans : Array.Empty<BackfillSpan>());
        return plan with { Source = source, Conflicts = overlap.Conflicts };
    }

    /// <summary>新人：登记了入职日、没有任何早于今天开始的分配——今天及以后才开始的分配还没有历史，回填到入职日改写不了已核算的日子。
    /// 一批对账开始时对这批员工定格一次：同一批里先跑的规则建出的回填分配会让后跑的规则不再把他当新人，结果就取决于执行顺序。</summary>
    private sealed record NewcomerSnapshot(IReadOnlySet<Guid> Scope, IReadOnlySet<Guid> Newcomers);

    private async Task<NewcomerSnapshot> SnapshotNewcomersAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly today)
    {
        var withHistory = (await _assignmentRepository.GetListByEmployeesInRangeAsync(employeeIds.ToList(), DateOnly.MinValue, today.AddDays(-1)))
            .Select(a => a.EmployeeId).ToHashSet();
        var newcomers = (await _employeeRepository.GetListByIdsAsync(employeeIds))
            .Where(e => e.FirstHireDate.HasValue && !withHistory.Contains(e.Id)).Select(e => e.Id).ToHashSet();
        return new NewcomerSnapshot(employeeIds.ToHashSet(), newcomers);
    }

    /// <summary>每个人今天之前可以回填的空档。起点：新人为入职日（所有入口），其他人为 <paramref name="backfillFrom"/>（只有 worker 传）；
    /// 不早于规则生效日，不进已封账周期（封账后的排班与结果已定格），也不改动任何已有分配（只补此人最后一段分配之后的日子）。
    /// 冲突 / 让位分析只从给定的那天往后看，所以区间里要逐段问「这段本规则管不管他」：同类对手规则只在自己的生效日与失效次日改变裁决，
    /// 以这些日子切段，每段问一次即与逐日裁决等价，开销只随规则条数增长、与入职日多早无关。归对手或冲突的段空着，其余的段各自回填。</summary>
    private async Task<Dictionary<Guid, List<BackfillSpan>>> ResolveBackfillAsync(AssignmentRule rule, IReadOnlyList<Employee> members, DateOnly today,
        DateOnly? backfillFrom, Func<Employee, bool> isNewcomer, IReadOnlyList<EmployeeAssignment> allAssignments, TagMembershipOverride? membership,
        RuleHypothesis hypothesis)
    {
        var yesterday = today.AddDays(-1);
        var lows = new Dictionary<Guid, DateOnly>();
        foreach (var employee in members)
        {
            if ((isNewcomer(employee) ? employee.FirstHireDate : backfillFrom) is not { } low) continue;
            if (rule.EffectiveDate > low) low = rule.EffectiveDate;
            if (employee.FirstHireDate is { } hire && hire > low) low = hire;
            var covered = allAssignments.Where(a => a.EmployeeId == employee.Id && a.EffectiveDate <= yesterday)
                .Select(a => a.ExpiryDate is { } e && e < yesterday ? e : yesterday)
                .DefaultIfEmpty(DateOnly.MinValue).Max();
            if (covered >= low) low = covered.AddDays(1);
            if (low <= yesterday) lows[employee.Id] = low;
        }
        if (lows.Count == 0) return new Dictionary<Guid, List<BackfillSpan>>();

        var closed = await _closedPeriods.GetClosedRangesAsync(lows.Values.Min(), yesterday);
        foreach (var (id, low) in lows.ToList())
        {
            var closedThrough = closed.Where(r => r.To >= low).Select(r => r.To).DefaultIfEmpty(DateOnly.MinValue).Max();
            if (closedThrough == DateOnly.MinValue) continue;
            if (closedThrough < yesterday) lows[id] = closedThrough.AddDays(1);
            else lows.Remove(id);
        }
        if (lows.Count == 0) return new Dictionary<Guid, List<BackfillSpan>>();

        var rivals = (rule.IsTagTarget ? await GetTagRulesAsync(hypothesis) : await GetDepartmentRulesAsync(hypothesis)).Where(r => r.Id != rule.Id);
        var earliest = lows.Values.Min();
        var checkpoints = rivals
            .SelectMany(r => new[] { r.EffectiveDate, r.ExpiryDate?.AddDays(1) ?? DateOnly.MaxValue })
            .Concat(lows.Values)
            .Where(d => d >= earliest && d <= yesterday)
            .Distinct().OrderByDescending(d => d).ToList();

        var spans = lows.Keys.ToDictionary(id => id, _ => new List<BackfillSpan>());
        var pending = members.Where(e => lows.ContainsKey(e.Id)).ToList();
        var segmentEnd = yesterday;
        foreach (var day in checkpoints)
        {
            var applicable = pending.Where(e => lows[e.Id] <= day).ToList();
            var onDay = rule.IsTagTarget
                ? await AnalyseTagOverlapAsync(rule, applicable, day, membership, hypothesis)
                : await AnalyseDepartmentOverlapAsync(rule, applicable, day, hypothesis);
            foreach (var employee in applicable)
            {
                if (onDay.Cutoffs.TryGetValue(employee.Id, out var cutoff) && cutoff.From == day) continue;
                var list = spans[employee.Id];
                // 相邻两段都可回填时并成一段：倒序遍历，新段接在已有段的前面
                if (list.Count > 0 && list[0].From == segmentEnd.AddDays(1)) list[0] = list[0] with { From = day };
                else list.Insert(0, new BackfillSpan(day, segmentEnd));
            }
            segmentEnd = day.AddDays(-1);
        }
        return spans;
    }

    /// <summary>算出撤销这条规则会改动哪些分配（未生效的整条撤掉，已生效的关到昨天），不落库。</summary>
    public virtual async Task<ExpansionPlan> PlanRemovalAsync(AssignmentRule rule, DateOnly? asOf = null)
    {
        var today = asOf ?? LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        return AssignmentRulePlanner.PlanRemoval(rule, today, await _assignmentRepository.GetListByRuleAsync(rule.Id));
    }

    /// <summary>执行计划。计划算出后到这里之间数据可能已被别人改动，找不到的分配跳过。</summary>
    public virtual async Task<ExpansionOutcome> ApplyAsync(ExpansionPlan plan)
    {
        if (plan.Changes.Count == 0) return ExpansionOutcome.Empty;

        var rows = (await _assignmentRepository.GetListByEmployeesInRangeAsync(plan.AffectedEmployeeIds.ToList(), DateOnly.MinValue, DateOnly.MaxValue))
            .ToDictionary(a => a.Id);

        // 删除要先做且立刻落库：同一事务里紧接着就要建新分配，待删的行还留在上下文里会被重叠校验当成冲突
        foreach (var change in plan.Changes.Where(c => c.Kind == PlannedChangeKind.Delete))
            if (rows.TryGetValue(change.AssignmentId!.Value, out var row))
                await _assignmentRepository.DeleteAsync(row, autoSave: true);

        foreach (var change in plan.Changes.Where(c => c.Kind is PlannedChangeKind.Close or PlannedChangeKind.UpdateExpiry))
        {
            if (!rows.TryGetValue(change.AssignmentId!.Value, out var row)) continue;
            await _assignmentRepository.UpdateAsync(change.Kind == PlannedChangeKind.Close
                ? row.Close(change.To!.Value)
                : row.SetPeriod(row.EffectiveDate, change.To));
        }

        foreach (var change in plan.Changes.Where(c => c.Kind == PlannedChangeKind.Create))
        {
            // 经领域服务建分配而不是直接插仓储：并发对账（规则保存与导入作业）撞在同一员工上时，同来源重叠在这里就被拦下，作业失败重试即可
            var assignment = await _assignmentManager.CreateAsync(CurrentTenant.Id, change.EmployeeId, change.ToGroupId!.Value, change.From, change.To, plan.Source, plan.RuleId);
            await _assignmentRepository.InsertAsync(assignment);
        }

        return new ExpansionOutcome(plan.Created, plan.Updated, plan.Closed, plan.AffectedEmployeeIds, plan.EarliestEffectiveDate, plan.Changes);
    }

    /// <summary>只对账这批员工相关的规则：命中他们现在的任一部门（或祖先部门上的含子部门规则）、命中他们所属的标签，
    /// 以及仍给他们开着分配的旧规则。命中的规则仍按自身的成员全量对账（不裁剪到这批员工），
    /// 以免同一条规则在不同入口下算出不同的结果。</summary>
    public virtual async Task<ExpansionOutcome> ExpandForEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly? asOf = null, DateOnly? backfillFrom = null)
    {
        if (employeeIds.Count == 0) return ExpansionOutcome.Empty;

        var today = asOf ?? LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var newcomers = await SnapshotNewcomersAsync(employeeIds, today);
        var total = ExpansionOutcome.Empty;
        foreach (var rule in await GetRulesCoveringAsync(employeeIds, today))
            total += await ApplyAsync(await PlanAsync(rule, membership: null, RuleHypothesis.None, today, backfillFrom, newcomers));
        return total;
    }

    /// <summary>这条规则的写操作会牵动的员工：它现在覆盖的人，加上仍持有它今天及以后分配的人（已调离或被排除，但分配还开着）。
    /// 改规则前后各取一次取并集，才能把「改之前归它、改之后不归它」的人也交给对手规则。</summary>
    public virtual async Task<IReadOnlyCollection<Guid>> GetAffectedEmployeeIdsAsync(AssignmentRule rule, DateOnly? asOf = null)
    {
        var today = asOf ?? LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var ids = (await ResolveScopeAsync(rule, membership: null)).Select(e => e.Id).ToHashSet();
        ids.UnionWith((await _assignmentRepository.GetListByRuleAsync(rule.Id)).Where(a => a.Overlaps(today, null)).Select(a => a.EmployeeId));
        return ids;
    }

    /// <summary>规则写入后的对账：先对账这条规则，再对账受影响员工身上的其它规则。
    /// 只对账这一条的话，它放掉的人要等下一次导入或日常对账才会被对手规则收回，期间落回默认组。
    /// 本规则先跑，与 <see cref="PlanAroundAsync"/> 合并预览的顺序一致。</summary>
    public virtual async Task<ExpansionOutcome> ExpandAroundAsync(AssignmentRule rule, IReadOnlyCollection<Guid> previouslyAffected, DateOnly? asOf = null)
    {
        var today = asOf ?? LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var employeeIds = previouslyAffected.Union(await GetAffectedEmployeeIdsAsync(rule, today)).ToList();
        var newcomers = await SnapshotNewcomersAsync(employeeIds, today);
        var outcome = await ApplyAsync(await PlanAsync(rule, membership: null, RuleHypothesis.None, today, backfillFrom: null, newcomers));
        return outcome + await ExpandOthersAsync(rule.Id, employeeIds, today, newcomers);
    }

    /// <summary>对账这批员工身上除 <paramref name="ruleId"/> 以外的规则，供删除规则后让对手规则当场接手。</summary>
    public virtual async Task<ExpansionOutcome> ExpandOthersAsync(Guid ruleId, IReadOnlyCollection<Guid> employeeIds, DateOnly? asOf = null)
    {
        if (employeeIds.Count == 0) return ExpansionOutcome.Empty;

        var today = asOf ?? LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        return await ExpandOthersAsync(ruleId, employeeIds, today, await SnapshotNewcomersAsync(employeeIds, today));
    }

    private async Task<ExpansionOutcome> ExpandOthersAsync(Guid ruleId, IReadOnlyCollection<Guid> employeeIds, DateOnly today, NewcomerSnapshot newcomers)
    {
        var total = ExpansionOutcome.Empty;
        foreach (var other in (await GetRulesCoveringAsync(employeeIds, today)).Where(r => r.Id != ruleId))
            total += await ApplyAsync(await PlanAsync(other, membership: null, RuleHypothesis.None, today, backfillFrom: null, newcomers));
        return total;
    }

    /// <summary><see cref="ExpandAroundAsync"/> 的预览：草稿自己的计划，加上受影响员工身上其它规则在「草稿已生效」假设下的计划。</summary>
    public virtual async Task<ExpansionPlan> PlanAroundAsync(AssignmentRule draft, IReadOnlyCollection<Guid> previouslyAffected, DateOnly? asOf = null)
    {
        var employeeIds = previouslyAffected.Union(await GetAffectedEmployeeIdsAsync(draft, asOf)).ToList();
        return await WithOthersAsync(await PlanAsync(draft, asOf), draft.Id, employeeIds, new RuleHypothesis(draft, null), asOf);
    }

    /// <summary>删除规则的预览：撤销计划，加上受影响员工身上其它规则在「这条规则已删除」假设下的计划。</summary>
    public virtual async Task<ExpansionPlan> PlanRemovalAroundAsync(AssignmentRule rule, DateOnly? asOf = null)
        => await WithOthersAsync(await PlanRemovalAsync(rule, asOf), rule.Id, await GetAffectedEmployeeIdsAsync(rule, asOf), new RuleHypothesis(null, rule.Id), asOf);

    /// <summary>其它规则都对着改动前的库规划，一条分配可能被本规则和对手各报一次（本规则接手时带目标组，对手让位时不带），
    /// 同一条 AssignmentId 只留先出现的那份。冲突只取本规则的：对手之间原有的冲突与这次改动无关。</summary>
    private async Task<ExpansionPlan> WithOthersAsync(ExpansionPlan mine, Guid ruleId, IReadOnlyCollection<Guid> employeeIds, RuleHypothesis hypothesis, DateOnly? asOf)
    {
        if (employeeIds.Count == 0) return mine;

        var today = asOf ?? LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var changes = mine.Changes.ToList();
        var seen = changes.Where(c => c.AssignmentId.HasValue).Select(c => c.AssignmentId!.Value).ToHashSet();
        foreach (var other in (await GetRulesCoveringAsync(employeeIds, today)).Where(r => r.Id != ruleId))
            foreach (var change in (await PlanAsync(other, membership: null, hypothesis, today, backfillFrom: null, newcomers: null)).Changes)
                if (change.AssignmentId is not { } id || seen.Add(id))
                    changes.Add(change);
        return mine with { Changes = changes };
    }

    /// <summary>命中这批员工的规则：他们现在的任一部门（或祖先部门上的含子部门规则）、他们所属的标签，以及仍给他们开着分配的旧规则。</summary>
    private async Task<List<AssignmentRule>> GetRulesCoveringAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly today)
    {
        var ownDepartmentIds = (await _employeeRepository.GetListByIdsAsync(employeeIds))
            .SelectMany(e => e.DepartmentIdsInOrder()).ToHashSet();
        var tree = new DepartmentAncestry(await _departmentRepository.GetListAsync());
        var ancestorDepartmentIds = ownDepartmentIds.SelectMany(tree.AncestorsOf).ToHashSet();
        var candidates = ownDepartmentIds.Count == 0
            ? new List<AssignmentRule>()
            : (await _ruleRepository.GetListByDepartmentIdsAsync(ownDepartmentIds.Union(ancestorDepartmentIds).ToList()))
                .Where(r => r.DepartmentId is { } d && (ownDepartmentIds.Contains(d) || (r.IncludeSubDepartments && ancestorDepartmentIds.Contains(d))))
                .ToList();
        candidates.AddRange(await GetTagRulesForAsync(employeeIds, ownDepartmentIds, ancestorDepartmentIds));

        // 调动过的员工按现在的部门/标签已经命中不到旧规则，但旧规则名下的分配还开着：不一并对账就永远关不掉
        var known = candidates.Select(c => c.Id).ToHashSet();
        var held = (await _assignmentRepository.GetListByEmployeesInRangeAsync(employeeIds.ToList(), today, DateOnly.MaxValue))
            .Where(a => a.Source.IsRuleGenerated() && a.RuleId.HasValue)
            .Select(a => a.RuleId!.Value).Distinct().Where(id => !known.Contains(id));
        foreach (var ruleId in held)
            if (await _ruleRepository.FindAsync(ruleId) is { } heldRule) candidates.Add(heldRule);
        return candidates;
    }

    /// <summary>对账这些规则覆盖的全部员工，而不只是这几条规则本身：规则到期让出的人要由仍然有效的对手规则收回，
    /// 只重跑到期的那条收不回来。以员工为单位走 <see cref="ExpandForEmployeesAsync"/>，命中他们的每一条规则都会被重新裁决。</summary>
    public virtual async Task<ExpansionOutcome> ExpandForRulesAsync(IReadOnlyCollection<AssignmentRule> rules, DateOnly? asOf = null, DateOnly? backfillFrom = null)
    {
        var employeeIds = new HashSet<Guid>();
        foreach (var rule in rules)
            employeeIds.UnionWith((await ResolveScopeAsync(rule, membership: null)).Select(e => e.Id));
        return await ExpandForEmployeesAsync(employeeIds, asOf, backfillFrom);
    }

    /// <summary>标签成员变动、标签停用后重新对账该标签名下的规则。</summary>
    public virtual async Task<ExpansionOutcome> ExpandForTagAsync(Guid tagId, DateOnly? asOf = null)
    {
        var total = ExpansionOutcome.Empty;
        foreach (var rule in await _ruleRepository.GetListByTagIdsAsync(new[] { tagId }))
            total += await ExpandAsync(rule, asOf);
        return total;
    }

    /// <summary>这个标签的成员换成待定的那一份之后，名下所有规则加起来会怎么变，再加上被放掉的人身上其它规则的接手。
    /// 标签成员的改动不属于任何一条规则，但会同时改动指向它的每一条，所以按标签而非按规则聚合，不落库。
    /// 其它规则同样拿假设成员规划：它们判断「这个人还归不归那个标签」读的必须是改动之后的成员，否则让位关系算不出来。</summary>
    public virtual async Task<ExpansionPlan> PlanForTagAsync(Guid tagId, TagMembershipOverride membership, DateOnly? asOf = null)
    {
        var today = asOf ?? LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var changes = new List<PlannedChange>();
        var conflicts = new List<RuleConflict>();
        var ownRuleIds = new HashSet<Guid>();
        foreach (var rule in await _ruleRepository.GetListByTagIdsAsync(new[] { tagId }))
        {
            ownRuleIds.Add(rule.Id);
            var plan = await PlanAsync(rule, membership, today);
            changes.AddRange(plan.Changes);
            conflicts.AddRange(plan.Conflicts);
        }

        var employeeIds = changes.Select(c => c.EmployeeId).Distinct().ToList();
        if (employeeIds.Count > 0)
        {
            // 与 PlanAroundAsync 同一条合并规则：一条分配可能被本标签的规则和对手各报一次，同一 AssignmentId 只留先出现的
            var seen = changes.Where(c => c.AssignmentId.HasValue).Select(c => c.AssignmentId!.Value).ToHashSet();
            foreach (var other in (await GetRulesCoveringAsync(employeeIds, today)).Where(r => !ownRuleIds.Contains(r.Id)))
                foreach (var change in (await PlanAsync(other, membership, RuleHypothesis.None, today, backfillFrom: null, newcomers: null)).Changes)
                    if (change.AssignmentId is not { } id || seen.Add(id))
                        changes.Add(change);
        }
        return new ExpansionPlan(Guid.Empty, changes) { Conflicts = conflicts };
    }

    /// <summary>规则覆盖的员工：部门规则取任一部门落在规则范围内的人。</summary>
    private async Task<List<Employee>> ResolveScopeAsync(AssignmentRule rule, TagMembershipOverride? membership)
    {
        if (rule.TagId is { } tagId) return await ResolveTagMembersAsync(tagId, membership);

        var departmentId = rule.DepartmentId!.Value;
        var memberDepartmentIds = rule.IncludeSubDepartments ? await _departmentRepository.GetDescendantIdsAsync(departmentId) : new List<Guid> { departmentId };
        return await _employeeRepository.GetListByDepartmentIdsAsync(memberDepartmentIds);
    }

    /// <summary>这个标签有没有被 <paramref name="membership"/> 假设覆盖，有就用假设的那一份，没有就照常从库里解析。</summary>
    private async Task<List<Employee>> ResolveTagMembersAsync(Guid tagId, TagMembershipOverride? membership)
        => membership != null && membership.TagId == tagId
            ? membership.Members.ToList()
            : await _tagMembers.ResolveAsync(tagId);

    /// <summary>本规则与其它同类规则在成员上的重叠结果：<paramref name="Cutoffs"/> 记下每个人从哪天起不再归本规则管（让位或冲突），
    /// 对手规则将来才生效时，那天之前仍由本规则管；<paramref name="Conflicts"/> 的人被同档、却指向不同组的规则同时覆盖，谁也不占。</summary>
    private sealed record RuleOverlap(IReadOnlyList<RuleConflict> Conflicts, Dictionary<Guid, MembershipCutoff> Cutoffs)
    {
        public static readonly RuleOverlap None = new(Array.Empty<RuleConflict>(), new Dictionary<Guid, MembershipCutoff>());
    }

    private async Task<RuleOverlap> AnalyseTagOverlapAsync(AssignmentRule rule, IReadOnlyList<Employee> members, DateOnly today, TagMembershipOverride? membership, RuleHypothesis hypothesis)
    {
        if (members.Count == 0) return RuleOverlap.None;

        var start = StartOf(rule, today);
        var mine = members.Select(e => e.Id).ToHashSet();
        var conflicts = new Dictionary<Guid, (DateOnly From, List<Guid> RuleIds)>();
        var yieldedFrom = new Dictionary<Guid, DateOnly>();

        foreach (var other in await GetOverlappingTagRulesAsync(rule, today, hypothesis))
        {
            var from = StartOf(other, start);
            var shared = (await ResolveTagMembersAsync(other.TagId!.Value, membership))
                .Where(e => AssignmentRulePlanner.IsMember(other, e) && mine.Contains(e.Id));
            foreach (var employee in shared)
            {
                if (other.Priority > rule.Priority)
                {
                    yieldedFrom[employee.Id] = yieldedFrom.TryGetValue(employee.Id, out var earlier) && earlier < from ? earlier : from;
                    continue;
                }
                // 本规则更高：对方让位给本规则，这里不做任何事，撤销在计划里走 ReplacedByThisRule
                if (other.Priority < rule.Priority) continue;
                // 同档同组：结果一样，不算冲突
                if (other.AttendanceGroupId == rule.AttendanceGroupId) continue;

                if (!conflicts.TryGetValue(employee.Id, out var conflict))
                    conflicts[employee.Id] = conflict = (from, new List<Guid> { rule.Id });
                else if (from < conflict.From)
                    conflicts[employee.Id] = conflict = (from, conflict.RuleIds);
                conflict.RuleIds.Add(other.Id);
            }
        }

        // 在冲突开始之前（或同一天）就已让位给更高规则的人不报冲突：那时他根本不归本规则管，报出来只会让使用者去改一件不相干的事
        var reported = conflicts.Where(kv => !yieldedFrom.TryGetValue(kv.Key, out var y) || kv.Value.From < y).ToList();
        var cutoffs = yieldedFrom.ToDictionary(kv => kv.Key, kv => new MembershipCutoff(kv.Value, false));
        foreach (var (employeeId, conflict) in reported)
            cutoffs[employeeId] = new MembershipCutoff(conflict.From, true);
        return new RuleOverlap(reported.Select(kv => new RuleConflict(kv.Key, kv.Value.RuleIds)).ToList(), cutoffs);
    }

    /// <summary>每个成员按其全部部门找出同样覆盖他的其它部门规则，连同本规则一起裁决。
    /// 对手规则可能将来才生效，所以从对账起点起、在每条对手的生效日各裁一次，取本规则第一次输掉的那天：
    /// 胜者不是本规则就从那天起让位；裁不出且本规则在僵持的那几条里就从那天起算冲突。已经输给别的规则的人不报冲突——他根本不归本规则管。</summary>
    private async Task<RuleOverlap> AnalyseDepartmentOverlapAsync(AssignmentRule rule, IReadOnlyList<Employee> members, DateOnly today, RuleHypothesis hypothesis)
    {
        if (members.Count == 0) return RuleOverlap.None;
        var others = Overlapping(rule, today, await GetDepartmentRulesAsync(hypothesis));
        if (others.Count == 0) return RuleOverlap.None;

        var start = StartOf(rule, today);
        var tree = new DepartmentAncestry(await _departmentRepository.GetListAsync());
        var conflicts = new List<RuleConflict>();
        var cutoffs = new Dictionary<Guid, MembershipCutoff>();
        foreach (var employee in members)
        {
            var departmentIds = employee.DepartmentIdsInOrder();
            var rivals = others.Where(o => AssignmentRulePlanner.IsMember(o, employee) && tree.Covers(o, departmentIds)).ToList();
            if (rivals.Count == 0) continue;

            var checkpoints = rivals.Select(r => StartOf(r, start)).Append(start).Distinct().Order();
            foreach (var day in checkpoints)
            {
                var resolution = DepartmentRuleArbiter.Resolve(rivals.Where(r => IsActiveOn(r, day)).Append(rule), tree.IsStrictlyMoreSpecific);
                if (resolution.Winner?.Id == rule.Id) continue;
                var isConflict = resolution.Conflicting.Any(r => r.Id == rule.Id);
                cutoffs[employee.Id] = new MembershipCutoff(day, isConflict);
                if (isConflict)
                    conflicts.Add(new RuleConflict(employee.Id, resolution.Conflicting.Select(r => r.Id).OrderBy(id => id != rule.Id).ToList()));
                break;
            }
        }
        return new RuleOverlap(conflicts, cutoffs);
    }

    /// <summary>规则在对账里起作用的第一天：生效日与 <paramref name="notBefore"/> 取晚者——对账不改写过去。</summary>
    private static DateOnly StartOf(AssignmentRule rule, DateOnly notBefore)
        => rule.EffectiveDate > notBefore ? rule.EffectiveDate : notBefore;

    private static bool IsActiveOn(AssignmentRule rule, DateOnly date)
        => rule.EffectiveDate <= date && (rule.ExpiryDate == null || rule.ExpiryDate >= date);

    /// <summary>生效区间与本规则重叠的其它规则。整段落在过去的不算——对账不改写过去。</summary>
    private static List<AssignmentRule> Overlapping(AssignmentRule rule, DateOnly today, IEnumerable<AssignmentRule> rules)
    {
        var from = StartOf(rule, today);
        return rules
            .Where(r => r.Id != rule.Id)
            .Where(r => r.EffectiveDate <= (rule.ExpiryDate ?? DateOnly.MaxValue) && (r.ExpiryDate ?? DateOnly.MaxValue) >= from)
            .ToList();
    }

    /// <summary>生效区间与本规则重叠的其它标签规则。整段落在过去的不算——对账不改写过去。
    /// 不按考勤组过滤：同组的高优先级规则也要让位，否则同一个人会长出两行等价分配。</summary>
    private async Task<List<AssignmentRule>> GetOverlappingTagRulesAsync(AssignmentRule rule, DateOnly today, RuleHypothesis hypothesis)
        => Overlapping(rule, today, (await GetTagRulesAsync(hypothesis)).Where(r => r.TagId.HasValue));

    /// <summary>库里的标签规则，按 <paramref name="hypothesis"/> 换掉或去掉其中一条——
    /// 供预览假设某条规则已经改动（如优先级提升）或已删除之后，其它规则据此重新对账；真实执行路径不带假设，等价于直接查库。</summary>
    private async Task<List<AssignmentRule>> GetTagRulesAsync(RuleHypothesis hypothesis)
        => hypothesis.ApplyTo(await _ruleRepository.GetTagRulesAsync());

    /// <summary>库里的部门规则，假设口径同 <see cref="GetTagRulesAsync"/>。</summary>
    private async Task<List<AssignmentRule>> GetDepartmentRulesAsync(RuleHypothesis hypothesis)
        => hypothesis.ApplyTo(await _ruleRepository.GetDepartmentRulesAsync());

    /// <summary>预览用的假设：<paramref name="Replacement"/> 换掉库里同 Id 的那条，<paramref name="RemovedId"/> 当作已删除。</summary>
    private sealed record RuleHypothesis(AssignmentRule? Replacement, Guid? RemovedId)
    {
        public static readonly RuleHypothesis None = new(null, null);

        /// <summary>替换同 Id 的那条；<see cref="Replacement"/> 是尚未入库的草稿（Id 在库里找不到）时改为追加——
        /// 否则「保存这条新规则会让谁让位」这类预览看不到它，其它规则仍会按草稿不存在时的样子对账。</summary>
        public List<AssignmentRule> ApplyTo(List<AssignmentRule> rules)
        {
            var kept = RemovedId is { } removed ? rules.Where(r => r.Id != removed).ToList() : rules;
            if (Replacement == null) return kept;
            var replaced = kept.Select(r => r.Id == Replacement.Id ? Replacement : r).ToList();
            return replaced.Any(r => r.Id == Replacement.Id) ? replaced : replaced.Append(Replacement).ToList();
        }
    }

    /// <summary>这批员工命中的标签规则：标签直接点名了他们，或标签的部门成员行覆盖了他们的部门。</summary>
    private async Task<List<AssignmentRule>> GetTagRulesForAsync(IReadOnlyCollection<Guid> employeeIds, IReadOnlyCollection<Guid> ownDepartmentIds, IReadOnlyCollection<Guid> ancestorDepartmentIds)
    {
        var rows = (await _tagMemberRepository.GetListByEmployeesAsync(employeeIds)).ToList();
        rows.AddRange((await _tagMemberRepository.GetListByDepartmentsAsync(ownDepartmentIds.Union(ancestorDepartmentIds).ToList()))
            .Where(m => m.DepartmentId is { } d && (ownDepartmentIds.Contains(d) || (m.IncludeSubDepartments && ancestorDepartmentIds.Contains(d)))));

        var tagIds = rows.Select(m => m.TagId).Distinct().ToList();
        return tagIds.Count == 0 ? new List<AssignmentRule>() : await _ruleRepository.GetListByTagIdsAsync(tagIds);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Authorize(AttendancePermissions.Assignments.Default)]
public class AssignmentRuleAppService : AttendanceAppService, IAssignmentRuleAppService
{
    private readonly IAssignmentRuleRepository _repository;
    private readonly IDepartmentRepository _departmentRepository;
    private readonly IEmployeeAssignmentRepository _assignmentRepository;
    private readonly IAttendanceGroupRepository _groupRepository;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IEmployeeTagRepository _tagRepository;
    private readonly AssignmentRuleExpander _expander;
    private readonly ScheduleRegenerationRequester _regeneration;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly ExpansionPlanDescriber _describer;

    public AssignmentRuleAppService(IAssignmentRuleRepository repository, IDepartmentRepository departmentRepository, IEmployeeAssignmentRepository assignmentRepository,
        IAttendanceGroupRepository groupRepository, IEmployeeRepository employeeRepository, IEmployeeTagRepository tagRepository, AssignmentRuleExpander expander,
        ScheduleRegenerationRequester regeneration, ITenantTimeZoneProvider tenantTimeZone, ExpansionPlanDescriber describer)
    {
        _repository = repository;
        _departmentRepository = departmentRepository;
        _assignmentRepository = assignmentRepository;
        _groupRepository = groupRepository;
        _employeeRepository = employeeRepository;
        _tagRepository = tagRepository;
        _expander = expander;
        _regeneration = regeneration;
        _tenantTimeZone = tenantTimeZone;
        _describer = describer;
    }

    public virtual async Task<AssignmentRuleDto> GetAsync(Guid id)
        => (await WithTagNamesAsync(new[] { ObjectMapper.Map<AssignmentRule, AssignmentRuleDto>(await _repository.GetAsync(id)) })).Single();

    public virtual async Task<PagedResultDto<AssignmentRuleDto>> GetListAsync(GetAssignmentRuleListInput input)
    {
        List<Guid>? departmentIds = null;
        List<Guid>? tagIds = null;
        if (!input.Filter.IsNullOrWhiteSpace())
        {
            // 关键字同时匹配部门名与标签名：使用者只知道自己要找哪群人，不知道那条规则当初是按部门建的还是按标签建的
            departmentIds = (await _departmentRepository.GetListByKeywordAsync(input.Filter)).Select(d => d.Id).ToList();
            tagIds = (await _tagRepository.GetListByKeywordAsync(input.Filter)).Select(t => t.Id).ToList();
        }
        var count = await _repository.GetCountAsync(departmentIds, tagIds);
        var list = await _repository.GetPagedListAsync(departmentIds, tagIds, input.SkipCount, input.MaxResultCount, input.Sorting);
        return new PagedResultDto<AssignmentRuleDto>(count, await WithTagNamesAsync(ObjectMapper.Map<List<AssignmentRule>, List<AssignmentRuleDto>>(list)));
    }

    [Authorize(AttendancePermissions.Assignments.Create)]
    public virtual async Task<AssignmentRuleDto> CreateAsync(CreateUpdateAssignmentRuleDto input)
    {
        await EnsureTargetExistsAsync(input);
        await EnsureGroupActiveAsync(input.AttendanceGroupId);
        if (input.TagId is { } tagId) await EnsureTagActiveAsync(tagId);
        var rule = await BuildAsync(GuidGenerator.Create(), input);
        await _repository.InsertAsync(rule, autoSave: true);
        return await ReconcileAsync(rule, rule.EffectiveDate, rule.ExpiryDate, Array.Empty<Guid>());
    }

    [Authorize(AttendancePermissions.Assignments.Update)]
    public virtual async Task<AssignmentRuleDto> UpdateAsync(Guid id, CreateUpdateAssignmentRuleDto input)
    {
        await EnsureTargetExistsAsync(input);
        var rule = await _repository.GetAsync(id);
        await EnsureSavableAsync(rule, input);
        var previousEffective = rule.EffectiveDate;
        var previousExpiry = rule.ExpiryDate;
        var previouslyAffected = await _expander.GetAffectedEmployeeIdsAsync(rule);
        if (input.TagId is { } tagId) rule.SetTagTarget(input.AttendanceGroupId, tagId, input.Priority);
        else rule.SetDepartmentTarget(input.AttendanceGroupId, input.DepartmentId!.Value, input.IncludeSubDepartments, input.Priority);
        rule.SetPeriod(input.EffectiveDate, input.ExpiryDate);
        rule.SetExcluded(input.ExcludedEmployeeIds);
        await _repository.UpdateAsync(rule, autoSave: true);
        return await ReconcileAsync(rule, previousEffective, previousExpiry, previouslyAffected);
    }

    [Authorize(AttendancePermissions.Assignments.Delete)]
    public virtual async Task DeleteAsync(Guid id)
    {
        var rule = await _repository.GetAsync(id);
        var assignments = await _assignmentRepository.GetListByRuleAsync(id);
        var affected = await _expander.GetAffectedEmployeeIdsAsync(rule);
        await _expander.ApplyAsync(await _expander.PlanRemovalAsync(rule));
        // 软删要先落库：紧接着的对手对账按库查规则，未落库的删除还查得到它
        await _repository.DeleteAsync(id, autoSave: true);
        var outcome = await _expander.ExpandOthersAsync(id, affected);

        // 撤销的分配把这些人交还给其它规则或默认组，那段排班要按剩余配置重新生成；对手接手的分配可能越过本规则的失效日
        var employeeIds = assignments.Select(a => a.EmployeeId).Union(outcome.AffectedEmployeeIds).Distinct().ToList();
        await _regeneration.RequestAsync(employeeIds, Earliest(rule.EffectiveDate, outcome.EarliestEffectiveDate), null);
    }

    [Authorize(AttendancePermissions.Assignments.Update)]
    public virtual async Task<ExpansionOutcomeDto> ExpandAsync(Guid id)
    {
        var rule = await _repository.GetAsync(id);
        var outcome = await _expander.ExpandAroundAsync(rule, Array.Empty<Guid>());
        await _regeneration.RequestAsync(outcome.AffectedEmployeeIds, Earliest(rule.EffectiveDate, outcome.EarliestEffectiveDate), null);
        return await DescribeAsync(outcome);
    }

    [Authorize(AttendancePermissions.Assignments.Update)]
    public virtual async Task<ExpansionOutcomeDto> ExpandAllAsync()
    {
        // 逐条入队而不是整体入队一次：每条规则的区间不同，合并成一个区间要么漏排要么把无关的人拖进来
        var total = ExpansionOutcome.Empty;
        foreach (var rule in await _repository.GetListAsync())
            total += await ExpandAndRegenerateAsync(rule);
        return await DescribeAsync(total);
    }

    [Authorize(AttendancePermissions.Assignments.Update)]
    public virtual async Task<ExpansionPlanDto> PreviewExpandAsync(Guid id)
    {
        var plan = await _expander.PlanAroundAsync(await _repository.GetAsync(id), Array.Empty<Guid>());
        return await _describer.DescribeAsync(plan, plan.RuleId);
    }

    [Authorize(AttendancePermissions.Assignments.Update)]
    public virtual async Task<ExpansionPlanDto> PreviewExpandAllAsync()
    {
        var changes = new List<PlannedChange>();
        foreach (var rule in await _repository.GetListAsync())
            changes.AddRange((await _expander.PlanAsync(rule)).Changes);
        return await _describer.DescribeAsync(new ExpansionPlan(Guid.Empty, changes), ruleId: null);
    }

    public virtual async Task<ExpansionPlanDto> PreviewSaveAsync(PreviewAssignmentRuleDto input)
    {
        await CheckPolicyAsync(input.Id.HasValue ? AttendancePermissions.Assignments.Update : AttendancePermissions.Assignments.Create);
        await EnsureTargetExistsAsync(input);
        // 预览要和它预览的那次保存校验一致，否则前端「先预览再保存」会被预览拦下本来能存的改动
        IReadOnlyCollection<Guid> previouslyAffected = Array.Empty<Guid>();
        if (input.Id is { } id)
        {
            var stored = await _repository.GetAsync(id);
            await EnsureSavableAsync(stored, input);
            previouslyAffected = await _expander.GetAffectedEmployeeIdsAsync(stored);
        }
        else
        {
            await EnsureGroupActiveAsync(input.AttendanceGroupId);
            if (input.TagId is { } tagId) await EnsureTagActiveAsync(tagId);
        }
        // 用同 Id 另建一个未跟踪的实例，而不是把改动套到取出来的实体上：ABP 在工作单元结束时会把被跟踪实体的改动写回去，预览就变成了保存
        var draft = await BuildAsync(input.Id ?? GuidGenerator.Create(), input);
        var plan = await _expander.PlanAsync(draft);
        var dto = await _describer.DescribeAsync(await _expander.PlanAroundAsync(draft, previouslyAffected), input.Id, draft);
        // 标签规则没有「更具体」的概念，裁定只看优先级与同组与否；这个数只对部门目标有意义
        if (!draft.IsTagTarget)
            dto.OverriddenMoreSpecificRules = await CountOverriddenMoreSpecificRulesAsync(draft);
        dto.NewConflictEmployees = await CountNewConflictEmployeesAsync(input.Id, plan);
        return dto;
    }

    /// <summary>数出有多少条更具体、优先级更低的其它部门规则会因为这条草稿丢掉至少一名成员——
    /// 提高父级规则的优先级等于整体压过下级，保存前必须让 HR 看到这个数，而不是保存后才发现。</summary>
    private async Task<int> CountOverriddenMoreSpecificRulesAsync(AssignmentRule draft)
    {
        var tree = new DepartmentAncestry(await _departmentRepository.GetListAsync());
        var candidates = (await _repository.GetDepartmentRulesAsync())
            .Where(r => r.Id != draft.Id && r.Priority < draft.Priority && tree.IsStrictlyMoreSpecific(r, draft));

        var count = 0;
        foreach (var candidate in candidates)
            if (await LosesMemberToAsync(candidate, draft)) count++;
        return count;
    }

    /// <summary>比较 <paramref name="candidate"/> 在草稿存在前后的对账计划：草稿存在后少了一次入职，
    /// 或多了一次它自己计划里原本没有的关闭/撤销，都算这个人被草稿抢走。</summary>
    private async Task<bool> LosesMemberToAsync(AssignmentRule candidate, AssignmentRule draft)
    {
        var baseline = await _expander.PlanAsync(candidate);
        var overridden = await _expander.PlanAsync(candidate, membership: null, ruleOverride: draft);

        var baselineCreates = baseline.Changes.Where(c => c.Kind == PlannedChangeKind.Create).Select(c => c.EmployeeId).ToHashSet();
        var overriddenCreates = overridden.Changes.Where(c => c.Kind == PlannedChangeKind.Create).Select(c => c.EmployeeId).ToHashSet();
        if (baselineCreates.Except(overriddenCreates).Any()) return true;

        var baselineAssignmentIds = baseline.Changes.Select(c => c.AssignmentId).ToHashSet();
        return overridden.Changes.Any(c => c.Kind is PlannedChangeKind.Close or PlannedChangeKind.Delete && !baselineAssignmentIds.Contains(c.AssignmentId));
    }

    /// <summary>草稿计划里冲突、而改动前（库里现状）不冲突的人数——只报这次改动新增的冲突。
    /// 按人求差集而不是人数相减：改动可能消掉一些老冲突又带来另一些新冲突，相减会让两者互相抵掉。</summary>
    private async Task<int> CountNewConflictEmployeesAsync(Guid? existingId, ExpansionPlan draftPlan)
    {
        var draftConflicts = draftPlan.Conflicts.Select(c => c.EmployeeId).ToHashSet();
        if (existingId is not { } id) return draftConflicts.Count;

        var storedPlan = await _expander.PlanAsync(await _repository.GetAsync(id));
        draftConflicts.ExceptWith(storedPlan.Conflicts.Select(c => c.EmployeeId));
        return draftConflicts.Count;
    }

    [Authorize(AttendancePermissions.Assignments.Delete)]
    public virtual async Task<ExpansionPlanDto> PreviewDeleteAsync(Guid id)
    {
        var plan = await _expander.PlanRemovalAroundAsync(await _repository.GetAsync(id));
        return await _describer.DescribeAsync(plan, plan.RuleId);
    }

    [Authorize(AttendancePermissions.Assignments.Update)]
    public virtual async Task<AssignmentRuleDto> PrioritiseAboveAsync(Guid id, PrioritiseRuleDto input)
    {
        var rule = await _repository.GetAsync(id);
        var below = await _repository.GetAsync(input.BelowRuleId);
        var previouslyAffected = await _expander.GetAffectedEmployeeIdsAsync(rule);
        await _repository.UpdateAsync(rule.PrioritiseAbove(below), autoSave: true);

        // 对方规则与本规则共享被抢的那批人，按受影响员工对账时会一并重跑：本规则收回，对方放掉
        return await ReconcileAsync(rule, rule.EffectiveDate, rule.ExpiryDate, previouslyAffected);
    }

    [Authorize(AttendancePermissions.Assignments.Update)]
    public virtual async Task<ExpansionPlanDto> PreviewPrioritiseAboveAsync(Guid id, PrioritiseRuleDto input)
    {
        var rule = await _repository.GetAsync(id);
        var below = await _repository.GetAsync(input.BelowRuleId);

        // 未跟踪的副本：PrioritiseAbove 会就地改 Priority，套在取出来的实体上等于提交
        var draft = await CloneWithPriorityAsync(rule, below);

        // 对方规则在「draft 已提升」的假设下规划：否则它仍会认为自己和库里未提升的 rule 同档，冲突判不掉、该收回的存量分配也不会收回
        var plan = await _expander.PlanAroundAsync(draft, await _expander.GetAffectedEmployeeIdsAsync(rule));
        return await _describer.DescribeAsync(plan with { RuleId = Guid.Empty }, id, draft);
    }

    [Authorize(AttendancePermissions.Assignments.Update)]
    public virtual async Task<AssignmentRuleDto> AddExclusionAsync(Guid id, RuleExclusionDto input)
        => await SetExcludedAsync(id, excluded => excluded.Append(input.EmployeeId));

    [Authorize(AttendancePermissions.Assignments.Update)]
    public virtual async Task<ExpansionPlanDto> PreviewAddExclusionAsync(Guid id, RuleExclusionDto input)
    {
        var rule = await _repository.GetAsync(id);

        // 未跟踪的副本：排除项是规则自己的状态，改在取出来的实体上等于提交
        var draft = await CloneWithExclusionAsync(rule, input.EmployeeId);

        // 被排除的人要由对手规则接手，预览与执行一样把对手的改动一并算上
        return await _describer.DescribeAsync(await _expander.PlanAroundAsync(draft, await _expander.GetAffectedEmployeeIdsAsync(rule)), id, draft);
    }

    [Authorize(AttendancePermissions.Assignments.Update)]
    public virtual async Task<AssignmentRuleDto> RemoveExclusionAsync(Guid id, Guid employeeId)
        => await SetExcludedAsync(id, excluded => excluded.Where(x => x != employeeId));

    public virtual async Task<RuleMembersDto> GetMembersAsync(Guid id)
    {
        var rule = await _repository.GetAsync(id);
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var mine = (await _assignmentRepository.GetListByRuleAsync(id)).Where(a => a.IsActiveOn(today)).ToList();
        var employeeIds = mine.Select(a => a.EmployeeId).Concat(rule.ExcludedEmployeeIds).Distinct().ToList();
        var employees = (await _employeeRepository.GetListByIdsAsync(employeeIds, includeDetails: true)).ToDictionary(e => e.Id);
        var departments = (await _departmentRepository.GetListAsync()).ToDictionary(d => d.Id);
        var activeToday = (await _assignmentRepository.GetListByEmployeesInRangeAsync(employeeIds, today, today)).ToLookup(a => a.EmployeeId);

        RuleMemberDto? Describe(Guid employeeId, EmployeeAssignment? own)
        {
            if (!employees.TryGetValue(employeeId, out var employee)) return null;
            var manual = activeToday[employeeId].FirstOrDefault(a => a.Source == AssignmentSource.Manual);
            // 手工、企微规则与花名册压过任何规则，与排班生成同一优先级；否则本规则的分配就是他的组。
            // 排除名单里的人没有本规则的分配，今天生效的那条（别的规则）才是他现在实际所属的组
            var governing = ScheduleGenerator.PickBySource(activeToday[employeeId].ToList());
            var current = governing != null && (governing.Source == AssignmentSource.Manual || governing.Source.IsPerEmployeeGenerated()) ? governing : own ?? governing;
            return new RuleMemberDto
            {
                EmployeeId = employeeId,
                EmployeeName = employee.Name,
                EmployeeNo = employee.EmployeeNo,
                WeComAccount = employee.FindExternalId(ExternalIdProvider.WeCom),
                DepartmentName = DepartmentPathText.Join(employee, departments),
                Status = employee.Status,
                CurrentGroupId = current?.AttendanceGroupId,
                ManualAssignmentId = manual?.Id,
                ExpiryDate = (own ?? current)?.ExpiryDate
            };
        }

        var assigned = mine.Select(a => Describe(a.EmployeeId, a)).OfType<RuleMemberDto>().ToList();
        return new RuleMembersDto
        {
            Assigned = assigned,
            Excluded = rule.ExcludedEmployeeIds.Select(employeeId => Describe(employeeId, null)).OfType<RuleMemberDto>().ToList(),
            OverriddenByManual = assigned.Where(m => m.ManualAssignmentId.HasValue).ToList()
        };
    }

    /// <summary>标签目标的规则列表里只有 TagId，补上标签名——列表要能读出「这条规则管的是哪群人」。</summary>
    private async Task<IReadOnlyList<AssignmentRuleDto>> WithTagNamesAsync(IReadOnlyList<AssignmentRuleDto> dtos)
    {
        var tagIds = dtos.Select(d => d.TagId).OfType<Guid>().Distinct().ToList();
        if (tagIds.Count == 0) return dtos;
        var names = (await _tagRepository.GetListByIdsAsync(tagIds)).ToDictionary(t => t.Id, t => t.Name);
        foreach (var dto in dtos.Where(d => d.TagId.HasValue))
            dto.TagName = names.GetValueOrDefault(dto.TagId!.Value);
        return dtos;
    }

    /// <summary>人群来自部门还是标签，必须恰好给一个。两个都给或都不给，规则覆盖谁就说不清了。</summary>
    private async Task EnsureTargetExistsAsync(CreateUpdateAssignmentRuleDto input)
    {
        if (input.DepartmentId.HasValue == input.TagId.HasValue)
            throw new BusinessException(AttendanceErrorCodes.AssignmentRuleTargetInvalid);
        if (input.DepartmentId is { } departmentId) await _departmentRepository.GetAsync(departmentId);
        else await _tagRepository.GetAsync(input.TagId!.Value);
    }

    private async Task<AssignmentRule> BuildAsync(Guid id, CreateUpdateAssignmentRuleDto input)
    {
        var rule = input.TagId is { } tagId
            ? AssignmentRule.ForTag(id, CurrentTenant.Id, input.AttendanceGroupId, tagId, input.EffectiveDate, input.ExpiryDate, input.Priority)
            : AssignmentRule.ForDepartment(id, CurrentTenant.Id, input.AttendanceGroupId, input.DepartmentId!.Value, input.IncludeSubDepartments, input.EffectiveDate, input.ExpiryDate, input.Priority);
        rule.SetExcluded(input.ExcludedEmployeeIds);
        return await Task.FromResult(rule);
    }

    /// <summary>用同 Id 另建一个未跟踪的副本，逐字段复制：同样是为了不让预览改到 <paramref name="rule"/> 那个被跟踪的实体上。</summary>
    private async Task<AssignmentRule> CloneAsync(AssignmentRule rule)
    {
        var clone = rule.IsTagTarget
            ? AssignmentRule.ForTag(rule.Id, rule.TenantId, rule.AttendanceGroupId, rule.TagId!.Value, rule.EffectiveDate, rule.ExpiryDate, rule.Priority)
            : AssignmentRule.ForDepartment(rule.Id, rule.TenantId, rule.AttendanceGroupId, rule.DepartmentId!.Value, rule.IncludeSubDepartments, rule.EffectiveDate, rule.ExpiryDate, rule.Priority);
        return await Task.FromResult(clone.SetExcluded(rule.ExcludedEmployeeIds));
    }

    private async Task<AssignmentRule> CloneWithPriorityAsync(AssignmentRule rule, AssignmentRule below)
        => (await CloneAsync(rule)).PrioritiseAbove(below);

    private async Task<AssignmentRule> CloneWithExclusionAsync(AssignmentRule rule, Guid employeeId)
    {
        var draft = await CloneAsync(rule);
        return draft.SetExcluded(draft.ExcludedEmployeeIds.Append(employeeId));
    }

    /// <summary>名单没变也照样对账：调用方要的是「这个人现在是不是真的被这条规则管着」，而不是「名单改了没有」。</summary>
    private async Task<AssignmentRuleDto> SetExcludedAsync(Guid id, Func<IEnumerable<Guid>, IEnumerable<Guid>> change)
    {
        var rule = await _repository.GetAsync(id);
        var previouslyAffected = await _expander.GetAffectedEmployeeIdsAsync(rule);
        var excluded = change(rule.ExcludedEmployeeIds).Distinct().ToList();
        if (!excluded.SequenceEqual(rule.ExcludedEmployeeIds))
            await _repository.UpdateAsync(rule.SetExcluded(excluded), autoSave: true);
        return await ReconcileAsync(rule, rule.EffectiveDate, rule.ExpiryDate, previouslyAffected);
    }

    /// <summary>规则是意图、分配是物化：保存后立刻对账，否则规则与分配会长期不一致，只能靠人记得去点展开。</summary>
    private async Task<AssignmentRuleDto> ReconcileAsync(AssignmentRule rule, DateOnly previousEffective, DateOnly? previousExpiry, IReadOnlyCollection<Guid> previouslyAffected)
    {
        var outcome = await _expander.ExpandAroundAsync(rule, previouslyAffected);
        // 缩短失效日、推后生效日或换部门都会让一段日子脱离这条规则，旧区间不一并重排就会留着按旧规则生成的排班行；
        // 对手规则接手的分配不受本规则失效日约束，上界交给重排按地平线夹紧
        var from = previousEffective < rule.EffectiveDate ? previousEffective : rule.EffectiveDate;
        await _regeneration.RequestAsync(outcome.AffectedEmployeeIds, Earliest(from, outcome.EarliestEffectiveDate), null);

        var dto = ObjectMapper.Map<AssignmentRule, AssignmentRuleDto>(rule);
        dto.LastExpansion = await DescribeAsync(outcome);
        return dto;
    }

    private async Task<ExpansionOutcomeDto> DescribeAsync(ExpansionOutcome outcome)
    {
        var dto = ObjectMapper.Map<ExpansionOutcome, ExpansionOutcomeDto>(outcome);
        dto.Changes = await _describer.DescribeAsync(outcome.Changes ?? Array.Empty<PlannedChange>());
        return dto;
    }

    private static DateOnly Earliest(DateOnly date, DateOnly? other) => other is { } o && o < date ? o : date;

    /// <summary>手动展开同样会改动分配，不入队重排就会把排班行留在对账前的状态。</summary>
    private async Task<ExpansionOutcome> ExpandAndRegenerateAsync(AssignmentRule rule)
    {
        var outcome = await _expander.ExpandAsync(rule);
        await _regeneration.RequestAsync(outcome.AffectedEmployeeIds, rule.EffectiveDate, rule.ExpiryDate);
        return outcome;
    }

    /// <summary>规则展开时直接经仓储写分配，不走分配服务的守卫；换组必须在这里拦，否则停用组会从展开路径重新长出分配。</summary>
    private async Task EnsureSavableAsync(AssignmentRule stored, CreateUpdateAssignmentRuleDto input)
    {
        var group = input.AttendanceGroupId != stored.AttendanceGroupId
            ? await EnsureGroupActiveAsync(input.AttendanceGroupId)
            : await _groupRepository.GetAsync(input.AttendanceGroupId);
        if (!group.IsActive && await StartsReachingIntoTheFutureAsync(stored, input.ExpiryDate))
            throw new BusinessException(AttendanceErrorCodes.AttendanceGroupInactive).WithData("AttendanceGroupId", group.Id);

        if (input.TagId is not { } tagId) return;
        if (tagId != stored.TagId) await EnsureTagActiveAsync(tagId);
        else if (!(await _tagRepository.GetAsync(tagId)).IsActive && await StartsReachingIntoTheFutureAsync(stored, input.ExpiryDate))
            throw new BusinessException(AttendanceErrorCodes.EmployeeTagInactive).WithData("TagId", tagId);
    }

    /// <summary>标签成员解析不看停用，指向停用标签的规则照常给人出分配，标签却已从列表里消失，HR 看不出这群人归谁管；
    /// 新建或改指标签时一律拒绝。停用前已在用的规则仍可编辑，只是不能再延到今天及以后。</summary>
    private async Task EnsureTagActiveAsync(Guid tagId)
    {
        if (!(await _tagRepository.GetAsync(tagId)).IsActive)
            throw new BusinessException(AttendanceErrorCodes.EmployeeTagInactive).WithData("TagId", tagId);
    }

    /// <summary>规则指向停用组等于持续给命中的人重新长出永远排不出班的分配，创建或换组时一律拒绝。</summary>
    private async Task<AttendanceGroup> EnsureGroupActiveAsync(Guid groupId)
    {
        var group = await _groupRepository.GetAsync(groupId);
        if (!group.IsActive)
            throw new BusinessException(AttendanceErrorCodes.AttendanceGroupInactive).WithData("AttendanceGroupId", groupId);
        return group;
    }

    /// <summary>这次改动是否把一条已经不覆盖今天及以后的规则改成覆盖今天及以后。目标（组或标签）已停用时，这等于给它新添了在用规则。</summary>
    private async Task<bool> StartsReachingIntoTheFutureAsync(AssignmentRule rule, DateOnly? newExpiry)
    {
        // 停用组或标签时只数了今天以后的规则，已过期的规则再往后延就绕过了那道门，展开时会把人重新分进去
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var storedReaches = !rule.ExpiryDate.HasValue || rule.ExpiryDate.Value >= today;
        var updatedReaches = !newExpiry.HasValue || newExpiry.Value >= today;
        return updatedReaches && !storedReaches;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Entities;

namespace JcStack.Attendance.Directory;

[Authorize(AttendancePermissions.EmployeeTags.Default)]
public class EmployeeTagAppService : AttendanceAppService, IEmployeeTagAppService
{
    private readonly IEmployeeTagRepository _repository;
    private readonly IEmployeeTagMemberRepository _memberRepository;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IDepartmentRepository _departmentRepository;
    private readonly IAssignmentRuleRepository _ruleRepository;
    private readonly EmployeeTagManager _manager;
    private readonly EmployeeTagMemberResolver _tagMembers;
    private readonly AssignmentRuleExpander _expander;
    private readonly ScheduleRegenerationRequester _regeneration;
    private readonly ExpansionPlanDescriber _describer;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public EmployeeTagAppService(IEmployeeTagRepository repository, IEmployeeTagMemberRepository memberRepository, IEmployeeRepository employeeRepository,
        IDepartmentRepository departmentRepository, IAssignmentRuleRepository ruleRepository, EmployeeTagManager manager,
        EmployeeTagMemberResolver tagMembers, AssignmentRuleExpander expander, ScheduleRegenerationRequester regeneration, ExpansionPlanDescriber describer,
        ITenantTimeZoneProvider tenantTimeZone)
    {
        _tagMembers = tagMembers;
        _repository = repository;
        _memberRepository = memberRepository;
        _employeeRepository = employeeRepository;
        _departmentRepository = departmentRepository;
        _ruleRepository = ruleRepository;
        _manager = manager;
        _expander = expander;
        _regeneration = regeneration;
        _describer = describer;
        _tenantTimeZone = tenantTimeZone;
    }

    public virtual async Task<EmployeeTagDto> GetAsync(Guid id)
        => (await DescribeAsync(new[] { await _repository.GetAsync(id) })).Single();

    public virtual async Task<PagedResultDto<EmployeeTagDto>> GetListAsync(GetEmployeeTagListInput input)
    {
        var count = await _repository.GetCountAsync(input.Filter, input.ActiveOnly);
        // 覆盖人数与引用规则数是现算的，只算当前页
        var items = await _repository.GetPagedListAsync(input.Filter, input.ActiveOnly, input.SkipCount, input.MaxResultCount, input.Sorting);
        return new PagedResultDto<EmployeeTagDto>(count, await DescribeAsync(items));
    }

    [Authorize(AttendancePermissions.EmployeeTags.Create)]
    public virtual async Task<EmployeeTagDto> CreateAsync(CreateUpdateEmployeeTagDto input)
    {
        var tag = await _manager.CreateAsync(input.Name, input.Description);
        tag.SetActive(input.IsActive);
        await _repository.InsertAsync(tag, autoSave: true);
        return await GetAsync(tag.Id);
    }

    [Authorize(AttendancePermissions.EmployeeTags.Update)]
    public virtual async Task<EmployeeTagDto> UpdateAsync(Guid id, CreateUpdateEmployeeTagDto input)
    {
        var tag = await _repository.GetAsync(id);
        await _manager.RenameAsync(tag, input.Name);
        if (tag.IsActive && !input.IsActive) await EnsureNoLiveRulesAsync(id);
        tag.SetDescription(input.Description).SetActive(input.IsActive);
        await _repository.UpdateAsync(tag, autoSave: true);
        return await GetAsync(id);
    }

    [Authorize(AttendancePermissions.EmployeeTags.Delete)]
    public virtual async Task DeleteAsync(Guid id)
    {
        var tag = await _repository.GetAsync(id);
        tag.EnsureEditable();
        var ruleCount = await _ruleRepository.GetCountByTagAsync(id);
        if (ruleCount > 0)
            throw new BusinessException(AttendanceErrorCodes.EmployeeTagInUse).WithData("RuleCount", ruleCount);

        await _memberRepository.DeleteByTagAsync(id);
        await _repository.DeleteAsync(id);
    }

    /// <summary>按员工反查他落在哪些在用标签里，含部门成员行带进来的那些。
    /// 标签数量少，一次全展开再倒排，比逐个员工查成员行省往返。</summary>
    public virtual async Task<ListResultDto<EmployeeTagsDto>> GetByEmployeesAsync(GetTagsByEmployeesInput input)
    {
        var result = input.EmployeeIds.Distinct().ToDictionary(id => id, id => new EmployeeTagsDto { EmployeeId = id });
        if (result.Count == 0) return new ListResultDto<EmployeeTagsDto>(new List<EmployeeTagsDto>());

        var tags = (await _repository.GetListByKeywordAsync(null, activeOnly: true)).ToDictionary(t => t.Id);
        var membersByTag = await _memberRepository.GetListByTagsAsync(tags.Keys.ToList());
        var namedByTag = membersByTag.Where(m => m.EmployeeId.HasValue)
            .ToLookup(m => m.TagId, m => m.EmployeeId!.Value);
        var expanded = await _tagMembers.ResolveManyAsync(tags.Keys.ToList());

        foreach (var (tagId, employees) in expanded)
            foreach (var employee in employees)
                if (result.TryGetValue(employee.Id, out var dto))
                    dto.Tags.Add(new TaggedByDto
                    {
                        TagId = tagId,
                        Name = tags[tagId].Name,
                        Named = namedByTag[tagId].Contains(employee.Id)
                    });

        return new ListResultDto<EmployeeTagsDto>(result.Values.ToList());
    }

    public virtual async Task<EmployeeTagMembersDto> GetMembersAsync(Guid id)
    {
        await _repository.GetAsync(id);
        return await DescribeMembersAsync(id);
    }

    [Authorize(AttendancePermissions.EmployeeTags.Update)]
    public virtual async Task<EmployeeTagMembersDto> AddEmployeesAsync(Guid id, AddTagEmployeesDto input)
    {
        var tag = await _repository.GetAsync(id);
        foreach (var employeeId in input.EmployeeIds.Distinct())
        {
            await _employeeRepository.GetAsync(employeeId);
            await _memberRepository.InsertAsync(await _manager.AddEmployeeAsync(tag, employeeId), autoSave: true);
        }
        // 整批加完只对账一次：逐人对账会把同一条规则重复展开 N 遍，并入队 N 个排班重排作业
        return await ReconcileAndDescribeAsync(id);
    }

    [Authorize(AttendancePermissions.EmployeeTags.Update)]
    public virtual async Task<EmployeeTagMembersDto> AddDepartmentAsync(Guid id, AddTagDepartmentDto input)
    {
        var tag = await _repository.GetAsync(id);
        await _departmentRepository.GetAsync(input.DepartmentId);
        await _memberRepository.InsertAsync(await _manager.AddDepartmentAsync(tag, input.DepartmentId, input.IncludeSubDepartments), autoSave: true);
        return await ReconcileAndDescribeAsync(id);
    }

    [Authorize(AttendancePermissions.EmployeeTags.Update)]
    public virtual async Task<EmployeeTagMembersDto> RemoveMemberAsync(Guid id, Guid memberId)
    {
        (await _repository.GetAsync(id)).EnsureEditable();
        var member = await _memberRepository.GetAsync(memberId);
        if (member.TagId != id) throw new EntityNotFoundException(typeof(EmployeeTagMember), memberId);

        await _memberRepository.DeleteAsync(member, autoSave: true);
        return await ReconcileAndDescribeAsync(id);
    }

    [Authorize(AttendancePermissions.EmployeeTags.Update)]
    public virtual async Task<EmployeeTagMembersDto> RemoveMembersAsync(Guid id, RemoveTagMembersDto input)
    {
        (await _repository.GetAsync(id)).EnsureEditable();
        var members = await GetMembersOfTagAsync(id, input.MemberIds);

        foreach (var member in members)
            await _memberRepository.DeleteAsync(member, autoSave: true);
        // 整批删完只对账一次，与批量加人同理
        return await ReconcileAndDescribeAsync(id);
    }

    [Authorize(AttendancePermissions.EmployeeTags.Update)]
    public virtual async Task<ExpansionPlanDto> PreviewAddEmployeesAsync(Guid id, AddTagEmployeesDto input)
    {
        // 成员行由 manager 造，走的就是 AddEmployeesAsync 那套校验；它只返回实体不落库，预览拿来当草稿是安全的
        var tag = await _repository.GetAsync(id);
        var additions = new List<EmployeeTagMember>();
        foreach (var employeeId in input.EmployeeIds.Distinct())
        {
            await _employeeRepository.GetAsync(employeeId);
            additions.Add(await _manager.AddEmployeeAsync(tag, employeeId));
        }
        return await PreviewMembershipAsync(id, rows => rows.AddRange(additions));
    }

    [Authorize(AttendancePermissions.EmployeeTags.Update)]
    public virtual async Task<ExpansionPlanDto> PreviewAddDepartmentAsync(Guid id, AddTagDepartmentDto input)
    {
        var tag = await _repository.GetAsync(id);
        await _departmentRepository.GetAsync(input.DepartmentId);
        var addition = await _manager.AddDepartmentAsync(tag, input.DepartmentId, input.IncludeSubDepartments);
        return await PreviewMembershipAsync(id, rows => rows.Add(addition));
    }

    [Authorize(AttendancePermissions.EmployeeTags.Update)]
    public virtual async Task<ExpansionPlanDto> PreviewRemoveMemberAsync(Guid id, Guid memberId)
    {
        // 与真正的移除同样校验归属：预览一条不属于这个标签的成员行，答案毫无意义
        var member = await _memberRepository.GetAsync(memberId);
        if (member.TagId != id) throw new EntityNotFoundException(typeof(EmployeeTagMember), memberId);

        return await PreviewMembershipAsync(id, rows => rows.RemoveAll(m => m.Id == memberId));
    }

    [Authorize(AttendancePermissions.EmployeeTags.Update)]
    public virtual async Task<ExpansionPlanDto> PreviewRemoveMembersAsync(Guid id, RemoveTagMembersDto input)
    {
        var members = await GetMembersOfTagAsync(id, input.MemberIds);
        var removed = members.Select(m => m.Id).ToHashSet();
        return await PreviewMembershipAsync(id, rows => rows.RemoveAll(m => removed.Contains(m.Id)));
    }

    /// <summary>先把整批成员行都取出并确认属于这个标签，再动手：只要有一条不属于，整批不生效。</summary>
    private async Task<List<EmployeeTagMember>> GetMembersOfTagAsync(Guid tagId, IEnumerable<Guid> memberIds)
    {
        var members = new List<EmployeeTagMember>();
        foreach (var memberId in memberIds.Distinct())
        {
            var member = await _memberRepository.GetAsync(memberId);
            if (member.TagId != tagId) throw new EntityNotFoundException(typeof(EmployeeTagMember), memberId);
            members.Add(member);
        }
        return members;
    }

    [Authorize(AttendancePermissions.EmployeeTags.Update)]
    public virtual async Task<ExpansionPlanDto> PreviewUpdateAsync(Guid id, CreateUpdateEmployeeTagDto input)
    {
        var tag = await _repository.GetAsync(id);
        await _manager.EnsureRenamableAsync(tag, input.Name);
        // 与保存同样拒绝：预览放行一次必被拒的停用，HR 拿到的是一份存不进去的计划
        if (tag.IsActive && !input.IsActive) await EnsureNoLiveRulesAsync(id);
        // 改名、描述、启停都不进成员解析，计划必然为空
        return new ExpansionPlanDto();
    }

    /// <summary>停用前确认名下没有今天或将来仍生效的分配规则。成员解析不看标签停没停用，
    /// 规则还在就会照常给人出分配——停用只会把标签从列表里藏起来，让 HR 误以为这群人已经不归它管。
    /// 已到期的规则不再驱动排班，不拦；要停用得先让规则到期或改指别的标签，这里不替 HR 关分配。</summary>
    private async Task EnsureNoLiveRulesAsync(Guid tagId)
    {
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var live = (await _ruleRepository.GetListByTagIdsAsync(new[] { tagId }))
            .Count(r => r.IsInEffectOnOrAfter(today));
        if (live > 0)
            throw new BusinessException(AttendanceErrorCodes.EmployeeTagInUse).WithData("RuleCount", live);
    }

    /// <summary>把这个标签的成员行取出来，按 <paramref name="mutate"/> 改成假设的那一份，算出名下规则会怎么变。
    /// 改的是取出来的列表副本，不是被跟踪的实体——否则工作单元结束时预览就变成了保存。</summary>
    private async Task<ExpansionPlanDto> PreviewMembershipAsync(Guid tagId, Action<List<EmployeeTagMember>> mutate)
    {
        // 标签不存在要报错，不能给出一份看起来「什么都不会变」的空预览；
        // 非手工标签整条只读，写入侧一律拒绝，预览不能替它答应下来
        (await _repository.GetAsync(tagId)).EnsureEditable();

        var rows = (await _memberRepository.GetListByTagAsync(tagId)).ToList();
        mutate(rows);
        var members = await _tagMembers.ExpandAsync(rows);
        var plan = await _expander.PlanForTagAsync(tagId, new TagMembershipOverride(tagId, members));
        return await _describer.DescribeAsync(plan, ruleId: null);
    }

    /// <summary>成员变了，名下规则覆盖的人就变了：先对账分配，再把受影响的人排班重排。
    /// 只对账不重排的话，人换了组，排班行还停在旧组上。</summary>
    private async Task ReconcileAsync(Guid tagId)
    {
        var rules = await _ruleRepository.GetListByTagIdsAsync(new[] { tagId });
        if (rules.Count == 0) return;

        var outcome = await _expander.ExpandForTagAsync(tagId);
        if (outcome.AffectedEmployeeIds.Count == 0) return;

        // 这些人身上的其它规则这时才轮得到他们：曾经让位给本标签规则的那些，不一并对账就再也长不回来，
        // 人会静默掉到部门规则或默认组。两批之间先落库：第二批取数是真查库，第一批的改动不落库，对手规则会按旧值继续让位。
        // 不在每条规则之后落库：同一批里的回填只补此人批次开始前最后一段分配之后的日子，批内落库会让后跑的规则少补一段
        await CurrentUnitOfWork!.SaveChangesAsync();
        var followUp = await _expander.ExpandForEmployeesAsync(outcome.AffectedEmployeeIds);

        var employeeIds = outcome.AffectedEmployeeIds.Union(followUp.AffectedEmployeeIds).ToList();
        var from = rules.Min(r => r.EffectiveDate);
        var to = rules.Any(r => r.ExpiryDate == null) ? (DateOnly?)null : rules.Max(r => r.ExpiryDate);
        if (followUp.Changes is { Count: > 0 } followUpChanges)
        {
            // 第二次动的是别的规则，它们的区间在这里查不到：下界取变更里最早的生效日；
            // 上界放开交给重排地平线——关掉一条分配腾出的是它原来的整段，而计划只记得新的失效日
            var followUpFrom = followUpChanges.Min(c => c.From);
            if (followUpFrom < from) from = followUpFrom;
            to = null;
        }

        await _regeneration.RequestAsync(employeeIds, from, to);
    }

    private async Task<EmployeeTagMembersDto> ReconcileAndDescribeAsync(Guid tagId)
    {
        await ReconcileAsync(tagId);
        return await DescribeMembersAsync(tagId);
    }

    private async Task<List<EmployeeTagDto>> DescribeAsync(IReadOnlyList<EmployeeTag> tags)
    {
        var dtos = ObjectMapper.Map<List<EmployeeTag>, List<EmployeeTagDto>>(tags.ToList());
        if (dtos.Count == 0) return dtos;

        var members = (await _memberRepository.GetListByTagsAsync(tags.Select(t => t.Id).ToList())).ToLookup(m => m.TagId);
        var rules = (await _ruleRepository.GetTagRulesAsync()).Where(r => r.TagId.HasValue).ToLookup(r => r.TagId!.Value);
        foreach (var dto in dtos)
        {
            dto.MemberCount = (await ResolveEmployeesAsync(members[dto.Id].ToList())).Count;
            dto.RuleCount = rules[dto.Id].Count();
        }
        return dtos;
    }

    private async Task<EmployeeTagMembersDto> DescribeMembersAsync(Guid tagId)
    {
        var rows = await _memberRepository.GetListByTagAsync(tagId);
        var employees = await ResolveEmployeesAsync(rows);
        var named = rows.Select(m => m.EmployeeId).OfType<Guid>().ToHashSet();

        var namedEmployees = (await _employeeRepository.GetListByIdsAsync(named.ToList(), includeDetails: true)).ToDictionary(e => e.Id);
        var departments = (await _departmentRepository.GetListAsync()).ToDictionary(d => d.Id);

        var rowDtos = new List<EmployeeTagMemberDto>();
        foreach (var row in rows)
            rowDtos.Add(new EmployeeTagMemberDto
            {
                Id = row.Id,
                EmployeeId = row.EmployeeId,
                EmployeeName = row.EmployeeId is { } employeeId ? namedEmployees.GetValueOrDefault(employeeId)?.Name : null,
                EmployeeNo = row.EmployeeId is { } no ? namedEmployees.GetValueOrDefault(no)?.EmployeeNo : null,
                WeComAccount = row.EmployeeId is { } wecomId ? namedEmployees.GetValueOrDefault(wecomId)?.FindExternalId(ExternalIdProvider.WeCom) : null,
                DepartmentId = row.DepartmentId,
                DepartmentName = row.DepartmentId is { } departmentId ? departments.GetValueOrDefault(departmentId)?.Name : null,
                IncludeSubDepartments = row.IncludeSubDepartments,
                CoveredCount = row.EmployeeId.HasValue ? 1 : (await ResolveEmployeesAsync(new[] { row })).Count
            });

        var alsoIn = await ResolveCrossTagsAsync(tagId, employees.Select(e => e.Id).ToHashSet());
        return new EmployeeTagMembersDto
        {
            Rows = rowDtos,
            Employees = employees.Select(e => new TaggedEmployeeDto
            {
                EmployeeId = e.Id,
                EmployeeName = e.Name,
                EmployeeNo = e.EmployeeNo,
                DepartmentName = DepartmentPathText.Join(e, departments),
                Named = named.Contains(e.Id),
                AlsoInTags = alsoIn.GetValueOrDefault(e.Id) ?? new List<string>()
            }).ToList()
        };
    }

    /// <summary>这批人还落在哪些别的在用标签里。和成员一起算出来随同一个响应下发：
    /// 前端再发一次按 id 反查的 GET，上百人的标签会把 URL 撑过请求行长度上限。</summary>
    private async Task<Dictionary<Guid, List<string>>> ResolveCrossTagsAsync(Guid tagId, HashSet<Guid> employeeIds)
    {
        var result = new Dictionary<Guid, List<string>>();
        if (employeeIds.Count == 0) return result;

        var others = (await _repository.GetListByKeywordAsync(null, activeOnly: true))
            .Where(t => t.Id != tagId).ToDictionary(t => t.Id, t => t.Name);
        if (others.Count == 0) return result;

        foreach (var (otherId, members) in await _tagMembers.ResolveManyAsync(others.Keys.ToList()))
            foreach (var member in members)
            {
                if (!employeeIds.Contains(member.Id)) continue;
                if (!result.TryGetValue(member.Id, out var names)) result[member.Id] = names = new List<string>();
                names.Add(others[otherId]);
            }
        return result;
    }

    /// <summary>成员行展开成员工后只留在职的：界面上的「这个标签管着多少人」说的是现在管着谁，
    /// 离职的人留在展开结果里是对账才需要的（要靠他们区分「离职」与「被移出标签」）。</summary>
    private async Task<List<Employee>> ResolveEmployeesAsync(IReadOnlyCollection<EmployeeTagMember> rows)
        => (await _tagMembers.ExpandAsync(rows)).Where(e => e.Status == EmployeeStatus.Active).ToList();
}

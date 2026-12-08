using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.ObjectMapping;
using Volo.Abp.Settings;
using Volo.Abp.Timing;

namespace JcStack.Attendance.Schedule;

/// <summary>把 <see cref="ExpansionPlan"/> 变成带逐人冲突的 <see cref="ExpansionPlanDto"/>。
/// 规则对账与标签成员预览共用同一套展开描述口径，各写一份的话，「一次展开计划长什么样」会给出两个答案。</summary>
public class ExpansionPlanDescriber : ITransientDependency
{
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IDepartmentRepository _departmentRepository;
    private readonly IAssignmentRuleRepository _repository;
    private readonly IEmployeeTagRepository _tagRepository;
    private readonly IAttendanceGroupRepository _groupRepository;
    private readonly IEmployeeAssignmentRepository _assignmentRepository;
    private readonly ISettingProvider _settingProvider;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IClock _clock;

    // 命名与 ApplicationService 基类的同名属性一致，搬过来的方法体里 ObjectMapper.Map(...) 才能一字不改
    protected IObjectMapper ObjectMapper { get; }

    public ExpansionPlanDescriber(IEmployeeRepository employeeRepository, IDepartmentRepository departmentRepository, IAssignmentRuleRepository repository,
        IEmployeeTagRepository tagRepository, IAttendanceGroupRepository groupRepository, IObjectMapper objectMapper,
        IEmployeeAssignmentRepository assignmentRepository, ISettingProvider settingProvider, ITenantTimeZoneProvider tenantTimeZone, IClock clock)
    {
        _employeeRepository = employeeRepository;
        _departmentRepository = departmentRepository;
        _repository = repository;
        _tagRepository = tagRepository;
        _groupRepository = groupRepository;
        ObjectMapper = objectMapper;
        _assignmentRepository = assignmentRepository;
        _settingProvider = settingProvider;
        _tenantTimeZone = tenantTimeZone;
        _clock = clock;
    }

    /// <summary>计划只带 Id，逐条补上姓名、工号、部门名与组名，让使用者能读懂将要发生什么。</summary>
    public virtual async Task<ExpansionPlanDto> DescribeAsync(ExpansionPlan plan, Guid? ruleId, AssignmentRule? draft = null)
        => new()
        {
            RuleId = ruleId,
            Created = plan.Created,
            Updated = plan.Updated,
            Closed = plan.Closed,
            Changes = await MarkShadowedAsync(await DescribeAsync(plan.Changes)),
            Conflicts = await DescribeAsync(plan.Conflicts, draft, draft?.Id ?? (plan.RuleId == Guid.Empty ? null : plan.RuleId))
        };

    /// <summary>冲突只带 Id，补上姓名与各条规则所挂的部门或标签、指向的组名——使用者要据此决定让哪一边。</summary>
    private async Task<List<RuleConflictDto>> DescribeAsync(IReadOnlyList<RuleConflict> conflicts, AssignmentRule? draft = null, Guid? targetRuleId = null)
    {
        if (conflicts.Count == 0) return new List<RuleConflictDto>();

        var employees = (await _employeeRepository.GetListByIdsAsync(conflicts.Select(c => c.EmployeeId).Distinct().ToList(), includeDetails: true))
            .ToDictionary(e => e.Id);
        var rules = (await _repository.GetTagRulesAsync()).Concat(await _repository.GetDepartmentRulesAsync()).ToDictionary(r => r.Id);
        // 预览的是尚未入库的草稿时，冲突里会带上它的 Id，库里查不到——调用方把草稿补进来
        if (draft != null) rules[draft.Id] = draft;
        var names = await ConflictingRuleNames.LoadAsync(rules.Values, _tagRepository, _departmentRepository, _groupRepository);

        return conflicts.Select(conflict => new RuleConflictDto
        {
            EmployeeId = conflict.EmployeeId,
            EmployeeName = employees.GetValueOrDefault(conflict.EmployeeId)?.Name,
            EmployeeNo = employees.GetValueOrDefault(conflict.EmployeeId)?.EmployeeNo,
            WeComAccount = employees.GetValueOrDefault(conflict.EmployeeId)?.FindExternalId(ExternalIdProvider.WeCom),
            Rules = conflict.RuleIds
                .Select(id => rules.GetValueOrDefault(id))
                .OfType<AssignmentRule>()
                .Select(r => names.Describe(r, isTarget: r.Id == targetRuleId))
                .OrderByDescending(r => r.Priority).ToList()
        }).ToList();
    }

    // AssignmentRuleAppService 的 ExpansionOutcome 描述也要靠它拼变更明细，故放宽到 internal 而非 private
    internal async Task<List<PlannedChangeDto>> DescribeAsync(IReadOnlyList<PlannedChange> changes)
    {
        var dtos = ObjectMapper.Map<List<PlannedChange>, List<PlannedChangeDto>>(changes.ToList());
        if (dtos.Count == 0) return dtos;

        var employees = (await _employeeRepository.GetListByIdsAsync(changes.Select(c => c.EmployeeId).Distinct().ToList(), includeDetails: true))
            .ToDictionary(e => e.Id);
        var departments = (await _departmentRepository.GetListAsync()).ToDictionary(d => d.Id);
        var groupNames = (await _groupRepository.GetListByIdsAsync(changes.SelectMany(c => new[] { c.FromGroupId, c.ToGroupId }).OfType<Guid>().Distinct().ToList()))
            .ToDictionary(g => g.Id, g => g.Name);
        foreach (var dto in dtos)
        {
            if (employees.TryGetValue(dto.EmployeeId, out var employee))
            {
                dto.EmployeeName = employee.Name;
                dto.EmployeeNo = employee.EmployeeNo;
                dto.WeComAccount = employee.FindExternalId(ExternalIdProvider.WeCom);
                dto.DepartmentName = DepartmentPathText.Join(employee, departments);
            }
            dto.FromGroupName = dto.FromGroupId is { } fromGroupId ? groupNames.GetValueOrDefault(fromGroupId) : null;
            dto.ToGroupName = dto.ToGroupId is { } toGroupId ? groupNames.GetValueOrDefault(toGroupId) : null;
        }
        return dtos;
    }

    /// <summary>来源优先级手工 &gt; 花名册 &gt; 规则：这一行真正改动的日子被这两类分配覆盖时，规则分配怎么变都不改变这个人实际归哪个组。
    /// 只预告规则分配的变化，HR 会以为已经换了组、还去白跑重算。只用于执行前的预览：执行之后原分配已经改掉，读不出改动前的区间。</summary>
    private async Task<List<PlannedChangeDto>> MarkShadowedAsync(List<PlannedChangeDto> dtos)
    {
        if (dtos.Count == 0) return dtos;
        // 一律算到排班地平线为止：不失效的一端没有终点，地平线之后也没有排班，谈不上被谁接管。
        // 只截不失效的一端会让「开放 → 地平线之后某天」的缩短被读成延长，也会把区间判到查询没覆盖的日子
        var today = LocalTime.ToLocalDate(_clock.Now, await _tenantTimeZone.GetAsync());
        var horizon = today.AddMonths(await _settingProvider.GetAsync<int>(AttendanceSettings.ScheduleHorizonMonths));

        // 关掉与改失效日的行带的是改动后的区间，生效日即原分配的生效日；从最早生效日查到地平线就能连原分配一起取回
        var from = dtos.Min(d => d.From);
        if (from > horizon) return dtos;
        var assignments = await _assignmentRepository.GetListByEmployeesInRangeAsync(dtos.Select(d => d.EmployeeId).Distinct().ToList(), from, horizon);
        var originals = assignments.ToDictionary(a => a.Id);
        var higher = assignments.Where(a => a.Source == AssignmentSource.Manual || a.Source.IsPerEmployeeGenerated()).ToList();
        if (higher.Count == 0) return dtos;
        // 指向已删除考勤组的分配排班时不算数，同样压不住规则
        var liveGroupIds = (await _groupRepository.GetListByIdsAsync(higher.Select(a => a.AttendanceGroupId).Distinct().ToList()))
            .Select(g => g.Id).ToHashSet();
        var byEmployee = higher.Where(a => liveGroupIds.Contains(a.AttendanceGroupId)).ToLookup(a => a.EmployeeId);

        foreach (var dto in dtos)
        {
            var original = dto.AssignmentId is { } id ? originals.GetValueOrDefault(id) : null;
            if (ChangedSpan(dto, original, horizon) is not { } span || span.From > span.To) continue;
            var (spanFrom, spanTo) = span;
            var covering = byEmployee[dto.EmployeeId].Where(a => a.Overlaps(spanFrom, spanTo)).ToList();
            if (covering.Count == 0) continue;
            dto.ShadowedBy = covering.Any(a => a.Source == AssignmentSource.Manual) ? AssignmentSource.Manual
                : covering.Any(a => a.Source == AssignmentSource.WeComRule) ? AssignmentSource.WeComRule : AssignmentSource.Roster;
            dto.ShadowedDays = CoveredDays(spanFrom, spanTo, covering);
            dto.ShadowedFully = dto.ShadowedDays == spanTo.DayNumber - spanFrom.DayNumber + 1;
        }
        return dtos;
    }

    /// <summary>这一行真正改动的日子：新建是新区间，撤销是整条原区间，关掉是被收回的那段，改失效日是新旧失效日之间那段（缩短收回、延长新增）。
    /// 读不到原分配时返回 null，不臆测。</summary>
    private static (DateOnly From, DateOnly To)? ChangedSpan(PlannedChangeDto dto, EmployeeAssignment? original, DateOnly horizon)
    {
        DateOnly End(DateOnly? date) => date is { } d && d < horizon ? d : horizon;
        switch (dto.Kind)
        {
            case PlannedChangeKind.Create:
            case PlannedChangeKind.Delete:
                return (dto.From, End(dto.To));
            case PlannedChangeKind.Close when original != null:
                return (dto.To!.Value.AddDays(1), End(original.ExpiryDate));
            case PlannedChangeKind.UpdateExpiry when original != null:
                var (oldEnd, newEnd) = (End(original.ExpiryDate), End(dto.To));
                return oldEnd > newEnd ? (newEnd.AddDays(1), oldEnd) : (oldEnd.AddDays(1), newEnd);
            default:
                return null;
        }
    }

    private static int CoveredDays(DateOnly from, DateOnly to, IReadOnlyList<EmployeeAssignment> covering)
    {
        var days = 0;
        var next = from;
        foreach (var a in covering.OrderBy(a => a.EffectiveDate))
        {
            var start = a.EffectiveDate > next ? a.EffectiveDate : next;
            var end = a.ExpiryDate is { } expiry && expiry < to ? expiry : to;
            if (start > end) continue;
            days += end.DayNumber - start.DayNumber + 1;
            next = end.AddDays(1);
        }
        return days;
    }
}

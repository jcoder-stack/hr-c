using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Timing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Timing;
using Volo.Abp.Validation;

namespace JcStack.Attendance.Schedule;

/// <summary>按场景在员工里找出需要人去处理的那些人。各场景共用同一批取数，只在最后的过滤上分叉。</summary>
public class AssignmentScenarioFinder : ITransientDependency
{
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IDepartmentRepository _departmentRepository;
    private readonly IEmployeeAssignmentRepository _assignmentRepository;
    private readonly IAssignmentRuleRepository _ruleRepository;
    private readonly EmployeeTagMemberResolver _tagMembers;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IClock _clock;

    public AssignmentScenarioFinder(IEmployeeRepository employeeRepository, IDepartmentRepository departmentRepository,
        IEmployeeAssignmentRepository assignmentRepository, IAssignmentRuleRepository ruleRepository,
        EmployeeTagMemberResolver tagMembers, ITenantTimeZoneProvider tenantTimeZone, IClock clock)
    {
        _employeeRepository = employeeRepository;
        _departmentRepository = departmentRepository;
        _assignmentRepository = assignmentRepository;
        _ruleRepository = ruleRepository;
        _tagMembers = tagMembers;
        _tenantTimeZone = tenantTimeZone;
        _clock = clock;
    }

    public virtual async Task<List<AssignmentScenarioItemDto>> FindAsync(GetAssignmentScenarioListInput input)
    {
        var today = LocalTime.ToLocalDate(_clock.Now, await _tenantTimeZone.GetAsync());
        var employees = (await GetScopeAsync(input.DepartmentId)).Where(e => e.Status == EmployeeStatus.Active).ToList();
        if (employees.Count == 0) return new List<AssignmentScenarioItemDto>();

        var departments = (await _departmentRepository.GetListAsync()).ToDictionary(d => d.Id);
        var activeToday = (await _assignmentRepository.GetListByEmployeesInRangeAsync(employees.Select(e => e.Id).ToList(), today, today))
            .ToLookup(a => a.EmployeeId);

        return input.Scenario switch
        {
            AssignmentScenario.NoAssignment => employees.Where(e => !activeToday[e.Id].Any()).Select(e => Item(e, departments)).ToList(),
            AssignmentScenario.ManualOverridesRule => ManualOverridesRule(employees, activeToday, departments),
            AssignmentScenario.ExpiringSoon => ExpiringSoon(employees, activeToday, today, RequireDays(input), departments),
            AssignmentScenario.ExcludedWithoutManual => await ExcludedWithoutManualAsync(employees, activeToday, today, departments),
            AssignmentScenario.RuleConflict => await RuleConflictAsync(employees, activeToday, today, departments),
            _ => throw new ArgumentOutOfRangeException(nameof(input), input.Scenario, null)
        };
    }

    private static int RequireDays(GetAssignmentScenarioListInput input)
        => input.ExpiringWithinDays ?? throw new AbpValidationException(new List<ValidationResult>
        {
            new("ExpiringSoon 场景必须给出几天内到期", new[] { nameof(GetAssignmentScenarioListInput.ExpiringWithinDays) })
        });

    private async Task<List<Employee>> GetScopeAsync(Guid? departmentId)
        => departmentId is { } id
            ? await _employeeRepository.GetListByDepartmentIdsAsync(await _departmentRepository.GetDescendantIdsAsync(id))
            : await _employeeRepository.GetActiveListAsync();

    private static List<AssignmentScenarioItemDto> ManualOverridesRule(List<Employee> employees, ILookup<Guid, EmployeeAssignment> activeToday, IReadOnlyDictionary<Guid, Department> departments)
    {
        var items = new List<AssignmentScenarioItemDto>();
        foreach (var employee in employees)
        {
            var manual = activeToday[employee.Id].FirstOrDefault(a => a.Source == AssignmentSource.Manual);
            var byRule = activeToday[employee.Id].FirstOrDefault(a => a.Source.IsRuleGenerated());
            if (manual == null || byRule == null) continue;
            items.Add(Item(employee, departments, manual, byRule.RuleId));
        }
        return items;
    }

    private static List<AssignmentScenarioItemDto> ExpiringSoon(List<Employee> employees, ILookup<Guid, EmployeeAssignment> activeToday, DateOnly today, int withinDays, IReadOnlyDictionary<Guid, Department> departments)
    {
        var deadline = today.AddDays(withinDays);
        var items = new List<AssignmentScenarioItemDto>();
        foreach (var employee in employees)
        {
            // 一个人可能同时有手工与规则分配，最早到期的那条决定他什么时候需要被处理
            var expiring = activeToday[employee.Id]
                .Where(a => a.ExpiryDate.HasValue && a.ExpiryDate.Value <= deadline)
                .OrderBy(a => a.ExpiryDate!.Value).FirstOrDefault();
            if (expiring != null) items.Add(Item(employee, departments, expiring, expiring.RuleId));
        }
        return items;
    }

    /// <summary>规则只在排除名单这一侧被读到：被排除的人不会有这条规则的分配，只能反过来从名单里找。
    /// 部门规则看的是「不排除他时本该管他的那条」——输给别的规则的那条排不排除他都一样，不该让他显得缺一条手工分配。</summary>
    private async Task<List<AssignmentScenarioItemDto>> ExcludedWithoutManualAsync(List<Employee> employees, ILookup<Guid, EmployeeAssignment> activeToday, DateOnly today, IReadOnlyDictionary<Guid, Department> departments)
    {
        var rules = await LoadRulesActiveOnAsync(today, departments);
        var excludingTagRules = rules.TagRules.Where(r => r.ExcludedEmployeeIds.Count > 0).ToList();

        var items = new List<AssignmentScenarioItemDto>();
        foreach (var employee in employees)
        {
            // 企微规则、花名册与手工同样是当天已定下归属的来源，被排除的部门规则对他不影响实际排班
            if (activeToday[employee.Id].Any(a => a.Source == AssignmentSource.Manual || a.Source.IsPerEmployeeGenerated())) continue;
            var resolution = DepartmentRuleArbiter.Resolve(rules.DepartmentRulesCovering(employee), rules.Tree.IsStrictlyMoreSpecific);
            var rule = (resolution.Winner is { } winner
                           ? (winner.ExcludedEmployeeIds.Contains(employee.Id) ? winner : null)
                           : resolution.Conflicting.FirstOrDefault(r => r.ExcludedEmployeeIds.Contains(employee.Id)))
                       ?? excludingTagRules.FirstOrDefault(r => r.ExcludedEmployeeIds.Contains(employee.Id) && rules.TagMembers[r.TagId!.Value].Contains(employee.Id));
            if (rule == null) continue;
            items.Add(Item(employee, departments, activeToday[employee.Id].FirstOrDefault(), rule.Id));
        }
        return items;
    }

    /// <summary>与对账同一口径：只算真正把他当成员的规则（排除名单上的不算），部门规则按优先级与上下级线裁决，标签规则只比最高档。
    /// 上层来源今天已定下归属的不算：手工、企微规则与花名册分配压过全部规则，标签规则分配压过部门规则。</summary>
    private async Task<List<AssignmentScenarioItemDto>> RuleConflictAsync(List<Employee> employees, ILookup<Guid, EmployeeAssignment> activeToday, DateOnly today, IReadOnlyDictionary<Guid, Department> departments)
    {
        var rules = await LoadRulesActiveOnAsync(today, departments);

        var items = new List<AssignmentScenarioItemDto>();
        foreach (var employee in employees)
        {
            var held = activeToday[employee.Id].ToList();
            if (held.Any(a => a.Source == AssignmentSource.Manual || a.Source.IsPerEmployeeGenerated())) continue;
            var decidedByTag = held.Any(a => a.Source == AssignmentSource.TagRule);
            var departmentRules = decidedByTag
                ? Enumerable.Empty<AssignmentRule>()
                : rules.DepartmentRulesCovering(employee).Where(r => !r.ExcludedEmployeeIds.Contains(employee.Id));
            var tagRules = rules.TagRules.Where(r => !r.ExcludedEmployeeIds.Contains(employee.Id) && rules.TagMembers[r.TagId!.Value].Contains(employee.Id)).ToList();
            var topTagRules = tagRules.Count == 0 ? tagRules : tagRules.Where(r => r.Priority == tagRules.Max(x => x.Priority)).ToList();

            var conflicting = DepartmentRuleArbiter.Resolve(departmentRules, rules.Tree.IsStrictlyMoreSpecific).Conflicting.FirstOrDefault()
                              ?? (topTagRules.Select(r => r.AttendanceGroupId).Distinct().Count() > 1 ? topTagRules.MinBy(r => r.Id) : null);
            if (conflicting == null) continue;
            items.Add(Item(employee, departments, activeToday[employee.Id].FirstOrDefault(), conflicting.Id));
        }
        return items;
    }

    private sealed record ActiveRules(List<AssignmentRule> DepartmentRules, List<AssignmentRule> TagRules, Dictionary<Guid, HashSet<Guid>> TagMembers, DepartmentAncestry Tree)
    {
        public IEnumerable<AssignmentRule> DepartmentRulesCovering(Employee employee)
        {
            var departmentIds = employee.DepartmentIdsInOrder();
            return DepartmentRules.Where(r => Tree.Covers(r, departmentIds));
        }
    }

    /// <summary>已过期或尚未生效的规则今天不管任何人，它的排除名单与冲突都不该让人显得需要处理。</summary>
    private async Task<ActiveRules> LoadRulesActiveOnAsync(DateOnly today, IReadOnlyDictionary<Guid, Department> departments)
    {
        var departmentRules = (await _ruleRepository.GetDepartmentRulesAsync()).Where(r => IsActiveOn(r, today)).ToList();
        var tagRules = (await _ruleRepository.GetTagRulesAsync()).Where(r => IsActiveOn(r, today)).ToList();
        var tagMembers = (await _tagMembers.ResolveManyAsync(tagRules.Select(r => r.TagId!.Value).Distinct().ToList()))
            .ToDictionary(x => x.Key, x => x.Value.Select(e => e.Id).ToHashSet());
        return new ActiveRules(departmentRules, tagRules, tagMembers, new DepartmentAncestry(departments.Values));
    }

    private static bool IsActiveOn(AssignmentRule rule, DateOnly date)
        => rule.EffectiveDate <= date && (rule.ExpiryDate == null || rule.ExpiryDate >= date);

    private static AssignmentScenarioItemDto Item(Employee employee, IReadOnlyDictionary<Guid, Department> departments, EmployeeAssignment? assignment = null, Guid? ruleId = null)
        => new()
        {
            EmployeeId = employee.Id,
            EmployeeName = employee.Name,
            EmployeeNo = employee.EmployeeNo,
            DepartmentName = DepartmentPathText.Join(employee, departments),
            CurrentGroupId = assignment?.AttendanceGroupId,
            AssignmentId = assignment?.Id,
            RuleId = ruleId,
            ExpiryDate = assignment?.ExpiryDate
        };
}

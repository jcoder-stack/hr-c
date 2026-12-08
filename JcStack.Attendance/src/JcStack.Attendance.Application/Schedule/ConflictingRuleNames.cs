using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Schedule;

/// <summary>把冲突规则写成人能读的一行：挂在哪个部门（路径）或标签、指向哪个考勤组。
/// 对账预览与配置巡检都要报冲突，名字各拼一份迟早会拼出两种写法。</summary>
public sealed class ConflictingRuleNames
{
    private readonly IReadOnlyDictionary<Guid, string> _tagNames;
    private readonly IReadOnlyDictionary<Guid, Department> _departments;
    private readonly IReadOnlyDictionary<Guid, AttendanceGroup> _groups;

    private ConflictingRuleNames(IReadOnlyDictionary<Guid, string> tagNames, IReadOnlyDictionary<Guid, Department> departments, IReadOnlyDictionary<Guid, AttendanceGroup> groups)
    {
        _tagNames = tagNames;
        _departments = departments;
        _groups = groups;
    }

    /// <param name="knownDepartments">调用方手上已有整棵部门树时传进来，省一次查库。</param>
    public static async Task<ConflictingRuleNames> LoadAsync(IEnumerable<AssignmentRule> rules, IEmployeeTagRepository tags,
        IDepartmentRepository departments, IAttendanceGroupRepository groups, IReadOnlyDictionary<Guid, Department>? knownDepartments = null)
    {
        var list = rules.ToList();
        var tagIds = list.Select(r => r.TagId).OfType<Guid>().Distinct().ToList();
        var tagNames = tagIds.Count == 0
            ? new Dictionary<Guid, string>()
            : (await tags.GetListByIdsAsync(tagIds)).ToDictionary(t => t.Id, t => t.Name);
        var departmentMap = knownDepartments
            ?? (list.Any(r => r.DepartmentId.HasValue)
                ? (await departments.GetListAsync()).ToDictionary(d => d.Id)
                : new Dictionary<Guid, Department>());
        var groupIds = list.Select(r => r.AttendanceGroupId).Distinct().ToList();
        var groupMap = groupIds.Count == 0
            ? new Dictionary<Guid, AttendanceGroup>()
            : (await groups.GetListByIdsAsync(groupIds)).ToDictionary(g => g.Id);
        return new ConflictingRuleNames(tagNames, departmentMap, groupMap);
    }

    public string? TargetName(AssignmentRule rule)
        => rule.TagId is { } tagId
            ? _tagNames.GetValueOrDefault(tagId)
            : rule.DepartmentId is { } departmentId ? DepartmentPathText.Format(DepartmentPathText.Path(departmentId, _departments)) : null;

    /// <param name="on">取这一天有效的那一版组名；不给时取组上最新一版。</param>
    public string? GroupName(Guid groupId, DateOnly? on = null)
        => _groups.GetValueOrDefault(groupId) is { } g ? (on is { } d ? g.AsOf(d) : g).Name : null;

    /// <param name="on">见 <see cref="GroupName"/>。</param>
    public ConflictingRuleDto Describe(AssignmentRule rule, bool isTarget = false, DateOnly? on = null)
        => new()
        {
            RuleId = rule.Id,
            TargetName = TargetName(rule),
            AttendanceGroupId = rule.AttendanceGroupId,
            AttendanceGroupName = GroupName(rule.AttendanceGroupId, on),
            Priority = rule.Priority,
            IsTarget = isTarget
        };
}

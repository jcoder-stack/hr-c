using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Schedule;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Import;

/// <summary>某人挂过的旧部门 → 这次花名册导入后这个人现在挂着的部门；部门不在本次名册时用来告诉 HR 原来的人去哪了。</summary>
public sealed record MovedEmployee(Guid EmployeeId, IReadOnlyList<(Guid Id, string Label)> Now);

/// <summary>部门不在本次花名册里只报告、不删除——花名册没有企微/HR 系统那样的部门 ID，
/// 改名或挪位置的部门会被当新部门建出来，旧部门上的规则和标签部门成员不会跟过去，只能人工核对着改。</summary>
public class StaleDepartmentReporter : DomainService
{
    private const int MaxListed = 20;
    private static readonly IReadOnlyList<(Guid Id, string Label)> NoDepartment = new[] { (Guid.Empty, "无部门") };
    private readonly IDepartmentRepository _departments;
    private readonly IAssignmentRuleRepository _rules;
    private readonly IEmployeeTagRepository _tags;
    private readonly IEmployeeTagMemberRepository _tagMembers;

    public StaleDepartmentReporter(IDepartmentRepository departments, IAssignmentRuleRepository rules, IEmployeeTagRepository tags, IEmployeeTagMemberRepository tagMembers)
    {
        _departments = departments; _rules = rules; _tags = tags; _tagMembers = tagMembers;
    }

    public virtual async Task<List<ImportOutcome>> ReportAsync(DepartmentPathSession session, IReadOnlyDictionary<Guid, Department> departmentsBefore,
        DateOnly today, IReadOnlyDictionary<Guid, List<MovedEmployee>> movedFrom)
    {
        var outcomes = new List<ImportOutcome>();

        // 上级改名后旧上级下仍挂着旧子部门，只看末级永远轮不到它，而部门规则常设在上级、含子部门。
        // 所以本身及所有下级都没被本次花名册碰到的部门才算旧部门
        var all = await _departments.GetListAsync();
        var byId = all.ToDictionary(d => d.Id);
        var inUse = new HashSet<Guid>();
        foreach (var id in session.Touched)
            for (var current = byId.GetValueOrDefault(id); current != null && inUse.Add(current.Id);)
                current = current.ParentId is { } parentId ? byId.GetValueOrDefault(parentId) : null;
        var stale = all.Where(d => !inUse.Contains(d.Id)).OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
        var children = all.Where(d => d.ParentId.HasValue).ToLookup(d => d.ParentId!.Value);
        var references = await CountLiveReferencesAsync(stale.Select(d => d.Id).ToList(), today);
        foreach (var department in stale.Where(d => references.ContainsKey(d.Id)))
        {
            // 下级也都是旧部门，原挂在下级的人一并算进上级的去向；同一人挂在几个下级只算一次
            var subtree = Subtree(department.Id, children);
            var moved = subtree.SelectMany(id => movedFrom.GetValueOrDefault(id) ?? new List<MovedEmployee>()).DistinctBy(m => m.EmployeeId).ToList();
            outcomes.Add(new ImportOutcome(0, ImportAction.Warning, null, null,
                DescribeStaleReferenced(department, departmentsBefore, moved, subtree.Count > 1, references[department.Id])));
        }
        var unreferenced = stale.Where(d => !references.ContainsKey(d.Id)).Select(d => PathBefore(d, departmentsBefore))
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (unreferenced.Count > 0)
            outcomes.Add(Warning($"{unreferenced.Count} 个部门不在本次花名册（未删除）：", unreferenced));

        return outcomes;
    }

    /// <summary>花名册没有企微部门 ID，企微里改名或挪位置的部门会被当成新部门建出来，旧部门上的规则和标签部门成员不会跟过去。
    /// 按名称或人员重合猜「是同一个部门」会把配置挪错地方，所以只数出仍在起作用的引用，交给 HR 改。</summary>
    private async Task<Dictionary<Guid, (int Rules, int TagMembers)>> CountLiveReferencesAsync(IReadOnlyCollection<Guid> departmentIds, DateOnly today)
    {
        var result = new Dictionary<Guid, (int Rules, int TagMembers)>();
        if (departmentIds.Count == 0) return result;

        var rules = (await _rules.GetListByDepartmentIdsAsync(departmentIds))
            .Where(r => r.IsInEffectOnOrAfter(today))
            .GroupBy(r => r.DepartmentId!.Value).ToDictionary(g => g.Key, g => g.Count());
        var members = await _tagMembers.GetListByDepartmentsAsync(departmentIds);
        var activeTags = members.Count == 0
            ? new HashSet<Guid>()
            : (await _tags.GetListByIdsAsync(members.Select(m => m.TagId).Distinct().ToList())).Where(t => t.IsActive).Select(t => t.Id).ToHashSet();
        var tagMembers = members.Where(m => activeTags.Contains(m.TagId))
            .GroupBy(m => m.DepartmentId!.Value).ToDictionary(g => g.Key, g => g.Count());

        foreach (var id in departmentIds)
        {
            var r = rules.GetValueOrDefault(id);
            var m = tagMembers.GetValueOrDefault(id);
            if (r + m > 0) result[id] = (r, m);
        }
        return result;
    }

    private static List<Guid> Subtree(Guid rootId, ILookup<Guid, Department> children)
    {
        var result = new List<Guid>();
        var visited = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(rootId);
        while (pending.Count > 0)
        {
            var id = pending.Pop();
            if (!visited.Add(id)) continue;
            result.Add(id);
            foreach (var child in children[id]) pending.Push(child.Id);
        }
        return result;
    }

    /// <summary>人的去向按账号比对导入前后的部门得出，是本次花名册里的事实，不是对新旧部门关系的推断。</summary>
    private static string DescribeStaleReferenced(Department department, IReadOnlyDictionary<Guid, Department> departmentsBefore,
        IReadOnlyList<MovedEmployee> moved, bool includesSubDepartments, (int Rules, int TagMembers) references)
    {
        var label = PathBefore(department, departmentsBefore);

        var scope = includesSubDepartments ? "该部门及其下级部门" : "该部门";
        string whereabouts;
        if (moved.Count == 0)
            whereabouts = $"本次花名册里没有原属{scope}的员工";
        else
        {
            var destinations = moved
                .SelectMany(m => m.Now.Count == 0 ? NoDepartment : m.Now)
                .GroupBy(x => x.Id)
                .Select(g => (g.First().Label, Count: g.Count()))
                .OrderByDescending(x => x.Count).ThenBy(x => x.Label, StringComparer.Ordinal)
                .Select(x => $"{x.Label}（{x.Count} 人）");
            whereabouts = includesSubDepartments
                ? $"原属{scope}的 {moved.Count} 人现在在 {string.Join("、", destinations)}"
                : $"原有的 {moved.Count} 人现在在 {string.Join("、", destinations)}";
        }

        var held = new List<string>();
        if (references.Rules > 0) held.Add($"{references.Rules} 条生效中的分配规则");
        if (references.TagMembers > 0) held.Add($"{references.TagMembers} 条启用中标签的部门成员");
        return $"部门 {label} 不在本次花名册，{whereabouts}；{label} 上还有 {string.Join("、", held)}，请改到新部门";
    }

    /// <summary>新旧两棵树下常有同名部门，只写名称分不清是哪一个，所以按导入前的部门树写路径。</summary>
    private static string PathBefore(Department department, IReadOnlyDictionary<Guid, Department> departmentsBefore)
    {
        var path = DepartmentPathText.Format(DepartmentPathText.Path(department.Id, departmentsBefore));
        return path.Length > 0 ? path : department.Name;
    }

    private static ImportOutcome Warning(string head, IEnumerable<string> items)
    {
        var list = items.ToList();
        var shown = string.Join("、", list.Take(MaxListed)) + (list.Count > MaxListed ? " …" : "");
        return new ImportOutcome(0, ImportAction.Warning, null, null, head + shown);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Schedule;

/// <summary>部门父链的内存视图，回答「部门规则覆盖不覆盖这个人」「两条部门规则是否在同一条线上」。
/// 部门树只有几百个节点，一次取回在内存里走父链，比逐层查库省往返。</summary>
public sealed class DepartmentAncestry
{
    private readonly IReadOnlyDictionary<Guid, Guid?> _parents;
    private readonly Dictionary<Guid, HashSet<Guid>> _ancestors = new();

    public DepartmentAncestry(IEnumerable<Department> departments)
    {
        _parents = departments.ToDictionary(d => d.Id, d => d.ParentId);
    }

    public IReadOnlySet<Guid> AncestorsOf(Guid departmentId)
    {
        if (_ancestors.TryGetValue(departmentId, out var cached)) return cached;
        var ancestors = new HashSet<Guid>();
        var current = _parents.GetValueOrDefault(departmentId);
        // 数据里出现环时停在第一个重复节点，避免把对账卡死
        while (current is { } parentId && parentId != departmentId && ancestors.Add(parentId))
            current = _parents.GetValueOrDefault(parentId);
        return _ancestors[departmentId] = ancestors;
    }

    /// <summary>规则挂在员工任一部门本身，或挂在其上级且含下级。</summary>
    public bool Covers(AssignmentRule rule, IEnumerable<Guid> employeeDepartmentIds)
        => rule.DepartmentId is { } ruleDepartmentId
           && employeeDepartmentIds.Any(d => d == ruleDepartmentId || (rule.IncludeSubDepartments && AncestorsOf(d).Contains(ruleDepartmentId)));

    /// <summary>a 所挂部门在 b 的子树内且不同于 b——同一条上下级线上 a 更具体。b 不含下级时它只管本部门，谈不上被谁细化。</summary>
    public bool IsStrictlyMoreSpecific(AssignmentRule a, AssignmentRule b)
        => a.DepartmentId is { } aDepartmentId && b.DepartmentId is { } bDepartmentId
           && aDepartmentId != bDepartmentId && b.IncludeSubDepartments && AncestorsOf(aDepartmentId).Contains(bDepartmentId);
}

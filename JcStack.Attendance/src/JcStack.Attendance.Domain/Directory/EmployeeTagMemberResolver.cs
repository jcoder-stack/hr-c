using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Directory;

/// <summary>把标签成员行展开成员工。规则对账、周期巡检与标签维护页共用同一套展开口径，
/// 各写一份的话，「这个标签管着谁」在三个地方会给出三个答案。</summary>
public class EmployeeTagMemberResolver : DomainService, ITransientDependency
{
    private readonly IEmployeeTagMemberRepository _members;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;

    public EmployeeTagMemberResolver(IEmployeeTagMemberRepository members, IEmployeeRepository employees, IDepartmentRepository departments)
    {
        _members = members;
        _employees = employees;
        _departments = departments;
    }

    public virtual async Task<List<Employee>> ResolveAsync(Guid tagId, CancellationToken cancellationToken = default)
        => await ExpandAsync(await _members.GetListByTagAsync(tagId, cancellationToken), cancellationToken);

    /// <summary>一次展开多个标签，按标签分组返回。逐个调 <see cref="ResolveAsync"/> 会把部门树取回很多遍。</summary>
    public virtual async Task<Dictionary<Guid, List<Employee>>> ResolveManyAsync(IReadOnlyCollection<Guid> tagIds, CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<Guid, List<Employee>>();
        if (tagIds.Count == 0) return result;

        var rowsByTag = (await _members.GetListByTagsAsync(tagIds, cancellationToken)).ToLookup(m => m.TagId);
        foreach (var tagId in tagIds)
            result[tagId] = await ExpandAsync(rowsByTag[tagId].ToList(), cancellationToken);
        return result;
    }

    /// <summary>成员 = 直接点名的员工 ∪ 部门成员行覆盖到的员工，对应企微标签的 userlist 与 partylist。
    /// 不按在职筛选：存量分配要靠离职的人也在名单里，才能区分「离职」与「被移出标签」。</summary>
    public virtual async Task<List<Employee>> ExpandAsync(IReadOnlyCollection<EmployeeTagMember> rows, CancellationToken cancellationToken = default)
    {
        if (rows.Count == 0) return new List<Employee>();

        var departmentIds = new List<Guid>();
        foreach (var row in rows.Where(m => m.DepartmentId.HasValue))
            departmentIds.AddRange(row.IncludeSubDepartments
                ? await _departments.GetDescendantIdsAsync(row.DepartmentId!.Value, cancellationToken)
                : new List<Guid> { row.DepartmentId!.Value });

        var byDepartment = departmentIds.Count == 0
            ? new List<Employee>()
            : await _employees.GetListByDepartmentIdsAsync(departmentIds.Distinct().ToList(), includeDetails: true, cancellationToken);
        var named = rows.Select(m => m.EmployeeId).OfType<Guid>().Distinct().ToList();
        var byName = named.Count == 0
            ? new List<Employee>()
            : await _employees.GetListByIdsAsync(named, includeDetails: true, cancellationToken);

        return byDepartment.Concat(byName).GroupBy(e => e.Id).Select(g => g.First()).ToList();
    }
}

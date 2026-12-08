using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Settlement;

/// <summary>
/// 一段区间里一个人可能换过组，而月报快照与异常清单每人只显示一个组：这里给出那一个组的名字。
/// </summary>
/// <remarks>
/// 组取自分配区间而不是日结果行上的 AttendanceGroupId。日结果只在有异常的那几天进入清单，
/// 按它挑「最多的那个组」挑出来的是异常最集中的组，而月报按整段的覆盖天数挑；同一个人两边会给出不同的组。
/// 两处共用这一个解析器，HR 才不会把两张表的差异当成 bug。
/// </remarks>
public class EmployeeGroupNameResolver : DomainService
{
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IAttendanceGroupRepository _groups;

    public EmployeeGroupNameResolver(IEmployeeAssignmentRepository assignments, IAttendanceGroupRepository groups)
    {
        _assignments = assignments; _groups = groups;
    }

    /// <summary>每人一个组名，逐日按来源优先级取当天生效的组，生效天数最多者胜；区间内没有分配的人给 null。入参里的每个 id 都有一项。
    /// 组名取区间末那天有效的那一版：一行只显示一个名字，按月报看的是这个月最后的叫法。</summary>
    public virtual async Task<Dictionary<Guid, string?>> ResolveAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, string?>();

        var candidates = await _assignments.GetListByEmployeesInRangeAsync(ids, from, to, cancellationToken);
        var names = (await _groups.GetListByIdsAsync(candidates.Select(a => a.AttendanceGroupId).Distinct().ToList(), cancellationToken: cancellationToken)).ToDictionary(g => g.Id, g => g.AsOf(to).Name);
        string? NameOf(Guid id) => names.GetValueOrDefault(id);
        // 组已删除的分配不参与：排班生成同样跳过它，改由下一优先级的分配顶上
        var assignments = candidates.Where(a => names.ContainsKey(a.AttendanceGroupId)).ToList();

        var dominant = assignments.GroupBy(a => a.EmployeeId).ToDictionary(g => g.Key, g => PeriodGroupResolver.DominantGroupId(g, from, to, NameOf));
        return ids.ToDictionary(id => id, id => dominant.GetValueOrDefault(id) is { } groupId ? NameOf(groupId) : null);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Schedule;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Settlement;

/// <summary>月报列表与导出共用的员工范围解析：部门并集 ∩ 考勤组并集。</summary>
public class PeriodEmployeeScope : ITransientDependency
{
    private readonly IDepartmentRepository _departments;
    private readonly IEmployeeRepository _employees;
    private readonly IEmployeeAssignmentRepository _assignments;

    public PeriodEmployeeScope(IDepartmentRepository departments, IEmployeeRepository employees, IEmployeeAssignmentRepository assignments)
    {
        _departments = departments; _employees = employees; _assignments = assignments;
    }

    /// <summary>返回 null 表示两个筛选都没给，即不限员工；空集合表示筛选命中不到任何人。</summary>
    public virtual Task<List<Guid>?> ResolveAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? departmentIds, bool includeSubDepartments, Guid? attendanceGroupId,
        CancellationToken cancellationToken = default)
        => ResolveByGroupsAsync(period, departmentIds, includeSubDepartments, attendanceGroupId.HasValue ? new[] { attendanceGroupId.Value } : Array.Empty<Guid>(), cancellationToken);

    /// <summary>多个考勤组取并集：周期内在其中任一组有生效分配的员工。其余约定同 <see cref="ResolveAsync"/>。</summary>
    public virtual async Task<List<Guid>?> ResolveByGroupsAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? departmentIds, bool includeSubDepartments, IReadOnlyCollection<Guid> attendanceGroupIds,
        CancellationToken cancellationToken = default)
    {
        var byDepartment = departmentIds is { Count: > 0 }
            ? await DepartmentScope.ResolveEmployeeIdsAsync(_departments, _employees, departmentIds, includeSubDepartments, cancellationToken)
            : null;
        List<Guid>? byGroup = null;
        foreach (var groupId in attendanceGroupIds.Distinct())
            byGroup = (byGroup ?? new List<Guid>()).Union(await _assignments.GetEmployeeIdsByGroupInRangeAsync(groupId, period.DateFrom, period.DateTo, cancellationToken)).ToList();

        if (byDepartment == null) return byGroup;
        if (byGroup == null) return byDepartment;
        return byDepartment.Intersect(byGroup).ToList();
    }
}

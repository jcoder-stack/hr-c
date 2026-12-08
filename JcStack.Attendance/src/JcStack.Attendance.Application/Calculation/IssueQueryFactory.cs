using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Settlement;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Calculation;

/// <summary>异常清单（按日、按人）与异常导出共用的筛选转换：导出的范围必须与 HR 在清单上看到的一致，所以只有这一份。
/// 部门按员工现在所属的部门展开（含下级时连同子部门），与网页清单同一口径。</summary>
public class IssueQueryFactory : ITransientDependency
{
    private readonly IDepartmentRepository _departments;
    private readonly IEmployeeRepository _employees;

    public IssueQueryFactory(IDepartmentRepository departments, IEmployeeRepository employees)
    {
        _departments = departments; _employees = employees;
    }

    /// <param name="departmentIds">多个部门取并集；含下级时每个部门都连同子部门。</param>
    /// <param name="attendanceGroupIds">多个考勤组取并集。</param>
    /// <param name="keyword">匹配员工姓名或工号；与部门、员工筛选取交集，没命中任何人时结果为空而不是不过滤。</param>
    public virtual async Task<IssueQuery> CreateAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> departmentIds, bool includeSubDepartments, Guid? employeeId, IReadOnlyCollection<Guid> attendanceGroupIds,
        IReadOnlyCollection<AttendanceIssueFlags> issueTypes, string? keyword = null)
    {
        var employeeIds = departmentIds.Count > 0
            ? await DepartmentScope.ResolveEmployeeIdsAsync(_departments, _employees, departmentIds, includeSubDepartments)
            : null;
        if (employeeId.HasValue) employeeIds = Intersect(employeeIds, new List<Guid> { employeeId.Value });
        if (!string.IsNullOrWhiteSpace(keyword)) employeeIds = Intersect(employeeIds, await _employees.GetIdsByKeywordAsync(keyword));

        return new IssueQuery
        {
            From = from, To = to, AttendanceGroupIds = attendanceGroupIds.Count == 0 ? null : attendanceGroupIds, EmployeeIds = employeeIds,
            IssueTypes = issueTypes.Count == 0 ? null : issueTypes.Aggregate(AttendanceIssueFlags.None, (mask, type) => mask | type)
        };
    }

    /// <summary>单选与多选两个入参合并去重。</summary>
    public static IReadOnlyCollection<Guid> Merge(Guid? single, IEnumerable<Guid> many)
        => (single.HasValue ? many.Append(single.Value) : many).Distinct().ToList();

    private static List<Guid> Intersect(List<Guid>? scope, List<Guid> other)
        => scope == null ? other : scope.Intersect(other).ToList();
}

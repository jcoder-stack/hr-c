using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Settlement;

public static class DepartmentScope
{
    public static Task<List<Guid>> ResolveEmployeeIdsAsync(IDepartmentRepository departments, IEmployeeRepository employees, Guid departmentId, bool includeSub, CancellationToken cancellationToken = default)
        => ResolveEmployeeIdsAsync(departments, employees, new[] { departmentId }, includeSub, cancellationToken);

    /// <summary>多个部门取并集。</summary>
    public static async Task<List<Guid>> ResolveEmployeeIdsAsync(IDepartmentRepository departments, IEmployeeRepository employees, IReadOnlyCollection<Guid> departmentIds, bool includeSub, CancellationToken cancellationToken = default)
    {
        var ids = new List<Guid>(departmentIds);
        if (includeSub)
            foreach (var departmentId in departmentIds)
                ids.AddRange(await departments.GetDescendantIdsAsync(departmentId, cancellationToken));
        return (await employees.GetListByDepartmentIdsAsync(ids.Distinct().ToList(), cancellationToken: cancellationToken)).Select(e => e.Id).ToList();
    }
}

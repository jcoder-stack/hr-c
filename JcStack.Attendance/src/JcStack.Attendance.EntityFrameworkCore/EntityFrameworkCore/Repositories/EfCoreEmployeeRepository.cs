using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Dynamic.Core;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class EfCoreEmployeeRepository : EfCoreAggregateRepository<Employee>, IEmployeeRepository
{
    private static readonly string[] SortFields = { nameof(Employee.EmployeeNo), nameof(Employee.ArchiveNo), nameof(Employee.Name), nameof(Employee.Status), nameof(Employee.HireDate), nameof(Employee.LeaveDate), nameof(Employee.CreationTime) };
    private const string DepartmentNameSortKey = "departmentName";

    public EfCoreEmployeeRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    // ExternalIds 与自动包含的 Departments 是两个平级子集合，单查询 Include 会产生笛卡尔积，拆分查询避免行数膨胀
    public override async Task<IQueryable<Employee>> WithDetailsAsync()
        => (await GetQueryableAsync()).Include(x => x.ExternalIds).AsSplitQuery();

    public virtual async Task<Employee?> FindByExternalIdAsync(ExternalIdProvider provider, string value, bool includeDetails = true, CancellationToken cancellationToken = default)
    {
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.FirstOrDefaultAsync(e => e.ExternalIds.Any(x => x.Provider == provider && x.Value == value), GetCancellationToken(cancellationToken));
    }

    public virtual async Task<Employee?> FindByEmployeeNoAsync(string employeeNo, bool includeDetails = true, CancellationToken cancellationToken = default)
    {
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.FirstOrDefaultAsync(e => e.EmployeeNo == employeeNo, GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Employee>> GetListByDepartmentIdsAsync(IReadOnlyCollection<Guid> departmentIds, bool includeDetails = false, CancellationToken cancellationToken = default)
    {
        var ids = departmentIds.ToList();
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.Where(e => e.Departments.Any(d => ids.Contains(d.DepartmentId))).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Employee>> GetPagedListAsync(string? filter, Guid? departmentId, EmployeeStatus? status, int skipCount, int maxResultCount, string? sorting, bool includeDetails = false, CancellationToken cancellationToken = default)
    {
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        var filtered = ApplyFilter(query, filter, departmentId, status);

        var (isDepartmentNameSort, descending) = ParseDepartmentNameSort(sorting);
        if (isDepartmentNameSort)
        {
            // DepartmentName 不再是标量属性，OrderBy(string) 够不到它：按企微导出顺序最靠前（Order == 0）的部门名排，
            // 没有部门的人落成空字符串，升序排最前、降序排最后，两个方向位置一致，不会让 HR 觉得漏了人。
            var db = await GetDbContextAsync();
            var firstDepartments = db.Set<EmployeeDepartment>().Where(ed => ed.Order == 0);
            var withDepartmentName =
                from e in filtered
                join ed in firstDepartments on e.Id equals ed.EmployeeId into eds
                from ed in eds.DefaultIfEmpty()
                join d in db.Departments on ed.DepartmentId equals (Guid?)d.Id into ds
                from d in ds.DefaultIfEmpty()
                select new { Employee = e, DepartmentName = d.Name ?? string.Empty };
            // 同名部门的人很多，不补 Id 做次序，分页时同一个人可能翻到两页、另一个人一页也见不到
            var ordered = descending
                ? withDepartmentName.OrderByDescending(x => x.DepartmentName)
                : withDepartmentName.OrderBy(x => x.DepartmentName);
            return await ordered.ThenBy(x => x.Employee.Id).Select(x => x.Employee)
                .Skip(skipCount).Take(maxResultCount)
                .ToListAsync(GetCancellationToken(cancellationToken));
        }

        return await filtered
            .OrderBy(SortingNormalizer.Normalize(sorting, SortFields, nameof(Employee.Name)))
            .ThenBy(e => e.Id)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    private static (bool IsDepartmentNameSort, bool Descending) ParseDepartmentNameSort(string? sorting)
    {
        if (string.IsNullOrWhiteSpace(sorting)) return (false, false);
        var parts = sorting.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!parts[0].Equals(DepartmentNameSortKey, StringComparison.OrdinalIgnoreCase)) return (false, false);
        var descending = parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
        return (true, descending);
    }

    public virtual async Task<long> GetCountAsync(string? filter, Guid? departmentId, EmployeeStatus? status, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), filter, departmentId, status).LongCountAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<Employee>> GetActiveListAsync(bool includeDetails = false, CancellationToken cancellationToken = default)
    {
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.Where(e => e.Status == EmployeeStatus.Active).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<bool> NameExistsAsync(string name, CancellationToken cancellationToken = default)
        => await (await GetDbSetAsync()).AnyAsync(e => e.Name == name, GetCancellationToken(cancellationToken));

    public virtual async Task<List<Employee>> GetListByNamesAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken = default)
    {
        var list = names.ToList();
        return await (await WithDetailsAsync()).Where(e => list.Contains(e.Name)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Employee>> GetListByIdsAsync(IReadOnlyCollection<Guid> ids, bool includeDetails = false, CancellationToken cancellationToken = default)
    {
        var idList = ids.ToList();
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.Where(e => idList.Contains(e.Id)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Employee>> GetListByExternalIdsAsync(ExternalIdProvider provider, IReadOnlyCollection<string> values, bool includeDetails = true, CancellationToken cancellationToken = default)
    {
        var list = values.ToList();
        if (list.Count == 0) return new List<Employee>();
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.Where(e => e.ExternalIds.Any(x => x.Provider == provider && list.Contains(x.Value))).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<DateOnly?> GetLatestRosterSeenOnAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).MaxAsync(e => e.RosterSeenOn, GetCancellationToken(cancellationToken));

    public virtual async Task<List<Guid>> GetIdsByKeywordAsync(string keyword, CancellationToken cancellationToken = default)
    {
        // 与员工列表同一个匹配器：姓名、工号、企微账号
        return await ApplyFilter(await GetQueryableAsync(), keyword, null, null)
            .Select(e => e.Id)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Employee>> GetListEmployedSinceAsync(Guid? departmentId, string? filter, DateOnly from, int maxResultCount, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), filter?.Trim(), departmentId, null)
            .Where(e => e.Status == EmployeeStatus.Active || (e.LeaveDate != null && e.LeaveDate >= from))
            .OrderBy(e => e.Name).ThenBy(e => e.Id)
            .Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));

    protected virtual IQueryable<Employee> ApplyFilter(IQueryable<Employee> query, string? filter, Guid? departmentId, EmployeeStatus? status)
        => query
            .WhereIf(!string.IsNullOrWhiteSpace(filter), e => e.Name.Contains(filter!)
                || (e.EmployeeNo != null && e.EmployeeNo.Contains(filter!))
                // 企微账号是导出里唯一稳定的键，HR 报问题时给的就是它
                || e.ExternalIds.Any(x => x.Value.Contains(filter!)))
            .WhereIf(departmentId.HasValue, e => e.Departments.Any(d => d.DepartmentId == departmentId!.Value))
            .WhereIf(status.HasValue, e => e.Status == status);
}

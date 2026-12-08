using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class EfCoreEmployeeRuleSpanRepository : EfCoreRepository<IAttendanceDbContext, EmployeeRuleSpan, Guid>, IEmployeeRuleSpanRepository
{
    public EfCoreEmployeeRuleSpanRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<EmployeeRuleSpan>> GetListByEmployeesInRangeAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        var query = await GetQueryableAsync();
        return await query
            .Where(s => ids.Contains(s.EmployeeId) && s.DateFrom <= to && s.DateTo >= from)
            .OrderBy(s => s.DateFrom)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeRuleSpan>> GetListByEmployeeAsync(Guid employeeId, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query
            .Where(s => s.EmployeeId == employeeId)
            .OrderBy(s => s.DateFrom)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeRuleSpan>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        var query = await GetQueryableAsync();
        return await query
            .Where(s => ids.Contains(s.EmployeeId))
            .OrderBy(s => s.DateFrom)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeRuleSpan>> GetListStartingByAsync(DateOnly to, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query
            .Where(s => s.DateFrom <= to)
            .OrderBy(s => s.EmployeeId).ThenBy(s => s.DateFrom)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeRuleSpan>> GetListByEmployeesStartingByAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        return await (await GetQueryableAsync())
            .Where(s => ids.Contains(s.EmployeeId) && s.DateFrom <= to)
            .OrderBy(s => s.EmployeeId).ThenBy(s => s.DateFrom)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<(long RuleId, string RuleName)>> GetRuleIdNamesAsync(CancellationToken cancellationToken = default)
        => (await (await GetQueryableAsync()).Where(s => s.WeComRuleId != null)
                .Select(s => new { RuleId = s.WeComRuleId!.Value, s.RuleName }).Distinct()
                .ToListAsync(GetCancellationToken(cancellationToken)))
            .Select(x => (x.RuleId, x.RuleName)).ToList();

    public virtual async Task<List<string>> GetRuleNamesAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Select(s => s.RuleName).Distinct().ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<Guid>> GetEmployeeIdsByRuleNamesAsync(IReadOnlyCollection<string> ruleNames, DateOnly to, CancellationToken cancellationToken = default)
    {
        var names = ruleNames.ToList();
        return await (await GetQueryableAsync())
            .Where(s => names.Contains(s.RuleName) && s.DateFrom <= to)
            .Select(s => s.EmployeeId).Distinct()
            .ToListAsync(GetCancellationToken(cancellationToken));
    }
}

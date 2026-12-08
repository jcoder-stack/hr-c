using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Policy;

public class EfCoreRuleGroupMappingRepository
    : EfCoreRepository<IAttendanceDbContext, RuleGroupMapping, Guid>, IRuleGroupMappingRepository
{
    public EfCoreRuleGroupMappingRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider)
        : base(dbContextProvider) { }

    public virtual async Task<List<RuleGroupMapping>> GetListAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).OrderBy(x => x.Name).ThenBy(x => x.EffectiveFrom).ToListAsync(GetCancellationToken(cancellationToken));

    // 去括号键无法在 SQL 里算；对应表只有几十行，整表取回内存比对
    public virtual async Task<List<RuleGroupMapping>> GetListByNameKeyAsync(string key, CancellationToken cancellationToken = default)
        => (await GetListAsync(cancellationToken))
            .Where(x => string.Equals(x.NameKey, key, StringComparison.OrdinalIgnoreCase))
            .ToList();
}

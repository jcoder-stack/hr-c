using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Policy;

public interface IRuleGroupMappingRepository : IBasicRepository<RuleGroupMapping, Guid>
{
    Task<List<RuleGroupMapping>> GetListAsync(CancellationToken cancellationToken = default);
    /// <summary>去括号键（<see cref="RuleNameKey.Normalize"/>）等于 <paramref name="key"/> 的全部登记，完整名称登记也在内。</summary>
    Task<List<RuleGroupMapping>> GetListByNameKeyAsync(string key, CancellationToken cancellationToken = default);
}

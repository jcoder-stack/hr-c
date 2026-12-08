using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Directory;

public interface IEmployeeRuleSpanRepository : IBasicRepository<EmployeeRuleSpan, Guid>
{
    /// <summary>取与 [from, to] 有交集的段。</summary>
    Task<List<EmployeeRuleSpan>> GetListByEmployeesInRangeAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    Task<List<EmployeeRuleSpan>> GetListByEmployeeAsync(Guid employeeId, CancellationToken cancellationToken = default);

    /// <summary>取这些员工的全部段，不按日期裁剪：并段要看完整历史，只取区间内的段会把区间外相邻的同名段切碎。</summary>
    Task<List<EmployeeRuleSpan>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken = default);

    /// <summary>这些员工起点不晚于 <paramref name="to"/> 的段，含早已结束的：延续到 [from, to] 里的可能正是它。</summary>
    Task<List<EmployeeRuleSpan>> GetListByEmployeesStartingByAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>带企微规则 id 的段里出现过的（id，规则名）组合，去重。</summary>
    Task<List<(long RuleId, string RuleName)>> GetRuleIdNamesAsync(CancellationToken cancellationToken = default);

    /// <summary>出现过的全部规则名（去重）。</summary>
    Task<List<string>> GetRuleNamesAsync(CancellationToken cancellationToken = default);

    /// <summary>有任一段用这些规则名、且起点不晚于 <paramref name="to"/> 的员工。</summary>
    Task<List<Guid>> GetEmployeeIdsByRuleNamesAsync(IReadOnlyCollection<string> ruleNames, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>全员起点不晚于 <paramref name="to"/> 的段：最后一段向后延续，[from, to] 里按哪条规则算要看到它之前的全部段。</summary>
    Task<List<EmployeeRuleSpan>> GetListStartingByAsync(DateOnly to, CancellationToken cancellationToken = default);
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Schedule;

public interface IEmployeeAssignmentRepository : IBasicRepository<EmployeeAssignment, Guid>
{
    Task<List<EmployeeAssignment>> GetListByEmployeeAsync(Guid employeeId, CancellationToken cancellationToken = default);
    Task<List<EmployeeAssignment>> GetListByEmployeesInRangeAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<List<EmployeeAssignment>> GetListByGroupInRangeAsync(Guid groupId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>在 [from, to] 内有该组生效分配的去重员工 id。</summary>
    Task<List<Guid>> GetEmployeeIdsByGroupInRangeAsync(Guid groupId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<List<EmployeeAssignment>> GetListByGroupAsync(Guid groupId, CancellationToken cancellationToken = default);
    /// <summary>指向该组、生效区间没有整段落进 <paramref name="excluding"/> 的分配数；相邻区间先合并再比，横跨两个已封周期的也算整段落进。</summary>
    Task<int> CountByGroupAsync(Guid groupId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default);
    Task<List<Guid>> GetEmployeeIdsActiveInRangeAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default);
    Task<List<EmployeeAssignment>> GetListByRuleAsync(Guid ruleId, CancellationToken cancellationToken = default);
    Task<List<EmployeeAssignment>> GetListByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);
    Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);
    /// <summary><paramref name="keywordEmployeeIds"/> 为 null 表示不按关键字过滤，空集合表示关键字没匹配到任何员工。</summary>
    Task<List<EmployeeAssignment>> GetPagedListAsync(Guid? employeeId, Guid? groupId, DateOnly? activeOn, IReadOnlyCollection<Guid>? keywordEmployeeIds, AssignmentSource? source, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default);
    Task<long> GetCountAsync(Guid? employeeId, Guid? groupId, DateOnly? activeOn, IReadOnlyCollection<Guid>? keywordEmployeeIds, AssignmentSource? source, CancellationToken cancellationToken = default);
}

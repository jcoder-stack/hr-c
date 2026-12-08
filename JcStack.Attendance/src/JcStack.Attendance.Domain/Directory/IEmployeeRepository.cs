using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Directory;

public interface IEmployeeRepository : IBasicRepository<Employee, Guid>
{
    Task<Employee?> FindByExternalIdAsync(ExternalIdProvider provider, string value, bool includeDetails = true, CancellationToken cancellationToken = default);
    Task<Employee?> FindByEmployeeNoAsync(string employeeNo, bool includeDetails = true, CancellationToken cancellationToken = default);
    Task<List<Employee>> GetListByDepartmentIdsAsync(IReadOnlyCollection<Guid> departmentIds, bool includeDetails = false, CancellationToken cancellationToken = default);
    Task<List<Employee>> GetPagedListAsync(string? filter, Guid? departmentId, EmployeeStatus? status, int skipCount, int maxResultCount, string? sorting, bool includeDetails = false, CancellationToken cancellationToken = default);
    Task<long> GetCountAsync(string? filter, Guid? departmentId, EmployeeStatus? status, CancellationToken cancellationToken = default);
    /// <summary>在 <paramref name="from"/> 当天或之后仍在职的人（含之后才离职的），可按部门与关键字（姓名、工号、企微账号）收窄，按姓名排；排班表要显示当月离职前的日子。</summary>
    Task<List<Employee>> GetListEmployedSinceAsync(Guid? departmentId, string? filter, DateOnly from, int maxResultCount, CancellationToken cancellationToken = default);
    Task<List<Employee>> GetActiveListAsync(bool includeDetails = false, CancellationToken cancellationToken = default);
    Task<List<Employee>> GetListByIdsAsync(IReadOnlyCollection<Guid> ids, bool includeDetails = false, CancellationToken cancellationToken = default);
    /// <summary>按关键字（姓名、工号或企微账号）取员工 Id，供各记录列表把关键字翻译成 EmployeeId 集合后再过滤。</summary>
    Task<List<Guid>> GetIdsByKeywordAsync(string keyword, CancellationToken cancellationToken = default);
    /// <summary>最近一次在职花名册的导入日期（各员工在册日期的最大值）；从未导入过花名册时为 null。</summary>
    Task<DateOnly?> GetLatestRosterSeenOnAsync(CancellationToken cancellationToken = default);
    /// <summary>未删除的员工里有没有叫这个名字的，含已离职。</summary>
    Task<bool> NameExistsAsync(string name, CancellationToken cancellationToken = default);
    Task<List<Employee>> GetListByNamesAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken = default);
    Task<List<Employee>> GetListByExternalIdsAsync(ExternalIdProvider provider, IReadOnlyCollection<string> values, bool includeDetails = true, CancellationToken cancellationToken = default);
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Directory;

public interface IEmployeeTagRepository : IBasicRepository<EmployeeTag, Guid>
{
    /// <summary>按关键字（名称）取标签，关键字为空时返回全部。</summary>
    Task<List<EmployeeTag>> GetListByKeywordAsync(string? filter, bool activeOnly = false, CancellationToken cancellationToken = default);

    /// <summary>列表页取一页，条件同 <see cref="GetListByKeywordAsync"/>。</summary>
    Task<List<EmployeeTag>> GetPagedListAsync(string? filter, bool activeOnly, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default);

    Task<long> GetCountAsync(string? filter, bool activeOnly, CancellationToken cancellationToken = default);

    Task<List<EmployeeTag>> GetListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>同名标签是否已存在（<paramref name="exceptId"/> 用于改名时排除自身）。</summary>
    Task<bool> NameExistsAsync(string name, Guid? exceptId = null, CancellationToken cancellationToken = default);
}

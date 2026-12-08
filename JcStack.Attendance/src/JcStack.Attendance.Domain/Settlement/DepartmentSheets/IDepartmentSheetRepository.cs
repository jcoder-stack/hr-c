using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Settlement;

public interface IDepartmentSheetRepository : IBasicRepository<DepartmentSheet, Guid>
{
    /// <summary>按顺序、再按名称。</summary>
    Task<List<DepartmentSheet>> GetOrderedListAsync(CancellationToken cancellationToken = default);
    Task<DepartmentSheet?> FindByNameAsync(string name, CancellationToken cancellationToken = default);
}

public interface IDepartmentSheetSourceRepository : IBasicRepository<DepartmentSheetSource, Guid>
{
    /// <summary>这个周期及更早周期的全部指定。</summary>
    Task<List<DepartmentSheetSource>> GetListUpToAsync(string periodCode, CancellationToken cancellationToken = default);
    Task<List<DepartmentSheetSource>> GetListByPeriodAsync(string periodCode, CancellationToken cancellationToken = default);
}

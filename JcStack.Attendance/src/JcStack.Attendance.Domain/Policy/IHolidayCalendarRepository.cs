using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Policy;

public interface IHolidayCalendarRepository : IBasicRepository<HolidayCalendar, Guid>
{
    Task<HolidayCalendar?> FindActiveAsync(string code, int year, bool includeDetails = true, CancellationToken cancellationToken = default);
    /// <summary>该编码是否存在任一年份的活动日历。</summary>
    Task<bool> ExistsActiveByCodeAsync(string code, CancellationToken cancellationToken = default);
    Task<HolidayCalendar?> FindDefaultAsync(int year, bool includeDetails = true, CancellationToken cancellationToken = default);
    /// <summary>该年所有带默认标记的日历，**含已停用的**：「每年一本默认」的唯一约束不看启用状态，存量数据里可能有停用了还标着默认的。不含明细。</summary>
    Task<List<HolidayCalendar>> GetDefaultListAsync(int year, CancellationToken cancellationToken = default);
    /// <summary>该年该编码的所有日历，启用与停用都算。不含明细。</summary>
    Task<List<HolidayCalendar>> GetListByCodeAsync(string code, int year, CancellationToken cancellationToken = default);
    Task<List<HolidayCalendar>> GetActiveListByCodesAsync(IReadOnlyCollection<string> codes, int year, CancellationToken cancellationToken = default);
    Task<List<HolidayCalendar>> GetPagedListAsync(string? filter, int? year, string? code, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default);
    Task<long> GetCountAsync(string? filter, int? year, string? code, CancellationToken cancellationToken = default);
}

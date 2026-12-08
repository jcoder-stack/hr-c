using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Dynamic.Core;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Policy;

public class EfCoreHolidayCalendarRepository : EfCoreRepository<IAttendanceDbContext, HolidayCalendar, Guid>, IHolidayCalendarRepository
{
    private static readonly string[] SortFields = { nameof(HolidayCalendar.Code), nameof(HolidayCalendar.Name), nameof(HolidayCalendar.Year), nameof(HolidayCalendar.IsActive), nameof(HolidayCalendar.IsDefault), nameof(HolidayCalendar.CreationTime) };

    public EfCoreHolidayCalendarRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<HolidayCalendar?> FindActiveAsync(string code, int year, bool includeDetails = true, CancellationToken cancellationToken = default)
    {
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.FirstOrDefaultAsync(x => x.Code == code && x.Year == year && x.IsActive, GetCancellationToken(cancellationToken));
    }

    public virtual async Task<bool> ExistsActiveByCodeAsync(string code, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).AnyAsync(x => x.Code == code && x.IsActive, GetCancellationToken(cancellationToken));

    public virtual async Task<HolidayCalendar?> FindDefaultAsync(int year, bool includeDetails = true, CancellationToken cancellationToken = default)
    {
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.FirstOrDefaultAsync(x => x.IsDefault && x.Year == year && x.IsActive, GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<HolidayCalendar>> GetDefaultListAsync(int year, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.IsDefault && x.Year == year).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<HolidayCalendar>> GetListByCodeAsync(string code, int year, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.Code == code && x.Year == year).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<HolidayCalendar>> GetActiveListByCodesAsync(IReadOnlyCollection<string> codes, int year, CancellationToken cancellationToken = default)
    {
        var codeList = codes.ToList();
        var query = await WithDetailsAsync();
        return await query.Where(x => codeList.Contains(x.Code) && x.Year == year && x.IsActive).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<HolidayCalendar>> GetPagedListAsync(string? filter, int? year, string? code, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await ApplyFilter(query, filter, year, code)
            .OrderBy(SortingNormalizer.Normalize(sorting, SortFields, $"{nameof(HolidayCalendar.Year)} desc, {nameof(HolidayCalendar.Code)}"))
            .ThenBy(x => x.Id)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<long> GetCountAsync(string? filter, int? year, string? code, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), filter, year, code).LongCountAsync(GetCancellationToken(cancellationToken));

    protected virtual IQueryable<HolidayCalendar> ApplyFilter(IQueryable<HolidayCalendar> query, string? filter, int? year, string? code)
        => query.WhereIf(!string.IsNullOrWhiteSpace(filter), x => x.Code.Contains(filter!) || x.Name.Contains(filter!))
            .WhereIf(year.HasValue, x => x.Year == year!.Value)
            .WhereIf(!string.IsNullOrWhiteSpace(code), x => x.Code.Contains(code!));
}

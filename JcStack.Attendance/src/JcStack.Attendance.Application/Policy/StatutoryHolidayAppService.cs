using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using Microsoft.AspNetCore.Authorization;

namespace JcStack.Attendance.Policy;

/// <summary>法定放假安排的读取与手动刷新；取数与缓存规则见 <see cref="StatutoryHolidayFetchManager"/>。</summary>
[Authorize(AttendancePermissions.HolidayCalendars.Default)]
public class StatutoryHolidayAppService : AttendanceAppService, IStatutoryHolidayAppService
{
    private readonly StatutoryHolidayFetchManager _fetchManager;

    public StatutoryHolidayAppService(StatutoryHolidayFetchManager fetchManager)
    {
        _fetchManager = fetchManager;
    }

    /// <summary>读缓存；该法域该年份没取到过就取一次。已经取到过的不再出网——公告不会改。</summary>
    public virtual async Task<StatutoryHolidayYearDto> GetAsync(int year)
    {
        var region = await GetHolidayRegionAsync();
        var cached = await _fetchManager.FindCachedAsync(year, region);
        if (cached is { Published: true }) return ToDto(cached, region);
        return await FetchAsync(year, region, cached);
    }

    /// <summary>强制重新取数。公告更正、或上次取数失败之后由人触发。</summary>
    [Authorize(AttendancePermissions.HolidayCalendars.Update)]
    public virtual async Task<StatutoryHolidayYearDto> RefreshAsync(int year)
    {
        var region = await GetHolidayRegionAsync();
        return await FetchAsync(year, region, await _fetchManager.FindCachedAsync(year, region));
    }

    private async Task<StatutoryHolidayYearDto> FetchAsync(int year, string region, StatutoryHolidayYear? cached)
    {
        var fetched = await _fetchManager.FetchAsync(year, region);
        // 没有对应法域的数据源不是错误，是一种部署形态（内网不通，或该法域还没接）。
        // 照常返回缓存，由界面说明为什么取不了数。
        return fetched == null ? ToDto(cached, region, feedConfigured: false) : ToDto(fetched, region);
    }

    private StatutoryHolidayYearDto ToDto(StatutoryHolidayYear? record, string region, bool feedConfigured = true) => record == null
        ? new StatutoryHolidayYearDto { Year = 0, Region = region, FeedConfigured = feedConfigured }
        : new StatutoryHolidayYearDto
        {
            Year = record.Year,
            Region = record.Region,
            SourceName = record.SourceName,
            FetchedAtUtc = record.FetchedAtUtc,
            Published = record.Published,
            LastAttemptAtUtc = record.LastAttemptAtUtc,
            LastError = record.LastError,
            FeedConfigured = feedConfigured,
            Entries = record.Entries
                .Select(e => new HolidayEntryDto { Date = e.Date, Type = e.Type, Description = e.Description })
                .ToList()
        };
}

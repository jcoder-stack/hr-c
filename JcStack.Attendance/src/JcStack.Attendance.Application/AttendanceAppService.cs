using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Localization;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settings;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance;

public abstract class AttendanceAppService : ApplicationService
{
    protected AttendanceAppService()
    {
        LocalizationResource = typeof(AttendanceResource);
        ObjectMapperContext = typeof(AttendanceApplicationModule);
    }

    /// <summary>法域来自租户设置，**不看当前请求的界面语言**：HR 把界面切成英文，
    /// 公司适用的仍是同一套节假日。设置留空时按设置定义的默认值（zh-CN）。</summary>
    protected async Task<string> GetHolidayRegionAsync()
    {
        var region = await SettingProvider.GetOrNullAsync(AttendanceSettings.HolidayRegion);
        return string.IsNullOrWhiteSpace(region) ? "zh-CN" : region.Trim();
    }

    /// <summary>本租户某年的法定放假安排缓存，只读、不出网。后台作业按宿主法域拉取，租户把法域写成 zh-Hans 之类的宽松写法时按名字查不到，
    /// 所以先按租户法域找，没有已发布的再取宿主法域那份；宿主那份可能属于别的法域，采不采用由调用方按 <see cref="StatutoryRegion.Matches"/> 判。</summary>
    protected async Task<StatutoryHolidayYear?> FindCachedStatutoryYearAsync(int year)
    {
        var fetcher = LazyServiceProvider.LazyGetRequiredService<StatutoryHolidayFetchManager>();
        var region = await GetHolidayRegionAsync();
        var cached = await fetcher.FindCachedAsync(year, region);
        if (cached is { Published: true }) return cached;

        string? hostRegion;
        using (CurrentTenant.Change(null))
            hostRegion = (await SettingProvider.GetOrNullAsync(AttendanceSettings.HolidayRegion))?.Trim();
        if (string.IsNullOrEmpty(hostRegion) || hostRegion == region) return cached;
        return await fetcher.FindCachedAsync(year, hostRegion) ?? cached;
    }

    /// <summary>把列表关键字翻成员工 Id 集合，交给各仓储的 keywordEmployeeIds 参数。
    /// null 与空集合必须分开：null 是「没给关键字、不过滤」，空集合是「关键字没命中任何人、结果为空」，
    /// 混同会让搜不到人退化成不过滤，把全量列表当成搜索结果返回。</summary>
    protected async Task<List<Guid>?> ResolveKeywordEmployeeIdsAsync(string? filter)
        => filter.IsNullOrWhiteSpace()
            ? null
            : await LazyServiceProvider.LazyGetRequiredService<IEmployeeRepository>().GetIdsByKeywordAsync(filter!);

    /// <summary>两个员工范围取交集：任一为 null 表示该侧不限制。空集合照样是空——关键字没命中人就不该被部门范围「救回」。</summary>
    protected static List<Guid>? IntersectEmployeeScopes(List<Guid>? left, List<Guid>? right)
    {
        if (left == null) return right;
        if (right == null) return left;
        var set = new HashSet<Guid>(right);
        return left.Where(set.Contains).ToList();
    }
}

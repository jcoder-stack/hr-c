using System;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Settings;
using Volo.Abp.Timing;

namespace JcStack.Attendance.Timing;

public class SettingTenantTimeZoneProvider : ITenantTimeZoneProvider, ITransientDependency
{
    private readonly ISettingProvider _settingProvider;
    private readonly ITimezoneProvider _timezoneProvider;

    public SettingTenantTimeZoneProvider(ISettingProvider settingProvider, ITimezoneProvider timezoneProvider)
    {
        _settingProvider = settingProvider;
        _timezoneProvider = timezoneProvider;
    }

    public virtual async Task<TimeZoneInfo> GetAsync()
    {
        var tzId = await _settingProvider.GetOrNullAsync(TimingSettingNames.TimeZone);
        return string.IsNullOrWhiteSpace(tzId) ? TimeZoneInfo.Utc : _timezoneProvider.GetTimeZoneInfo(tzId);
    }
}

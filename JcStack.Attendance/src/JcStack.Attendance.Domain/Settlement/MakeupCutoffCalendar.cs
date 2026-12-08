using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Volo.Abp.Domain.Services;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Settlement;

/// <summary>核算截止取法的唯一入口：补卡与请假/外出/出差各有一个设置，取法相同；核算取数与异常工作台共用同一份周期与设置，避免各处算法漂移。</summary>
public class MakeupCutoffCalendar : DomainService
{
    private readonly IAttendancePeriodRepository _periods;
    private readonly ISettingProvider _settings;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public MakeupCutoffCalendar(IAttendancePeriodRepository periods, ISettingProvider settings, ITenantTimeZoneProvider tenantTimeZone)
    {
        _periods = periods;
        _settings = settings;
        _tenantTimeZone = tenantTimeZone;
    }

    public virtual Task<MakeupCutoffLookup> BuildAsync(DateOnly from, DateOnly to)
        => BuildAsync(AttendanceSettings.CalcMakeupAcceptanceDays, from, to);

    public virtual Task<MakeupCutoffLookup> BuildForRequestsAsync(DateOnly from, DateOnly to)
        => BuildAsync(AttendanceSettings.CalcRequestAcceptanceDays, from, to);

    private async Task<MakeupCutoffLookup> BuildAsync(string settingName, DateOnly from, DateOnly to)
    {
        var tz = await _tenantTimeZone.GetAsync();
        var raw = await _settings.GetOrNullAsync(settingName);
        if (string.IsNullOrEmpty(raw)) return new MakeupCutoffLookup(Array.Empty<PeriodRange>(), 1, null, tz);

        var days = int.Parse(raw);
        var periods = (await _periods.GetListAsync(from, to)).Select(p => new PeriodRange(p.Code, p.DateFrom, p.DateTo)).ToList();
        var startDay = await _settings.GetAsync<int>(AttendanceSettings.PeriodStartDay);
        return new MakeupCutoffLookup(periods, startDay, days, tz);
    }
}

using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;

namespace JcStack.Attendance.Policy;

/// <summary>下一年默认日历的就绪状态，供日历页与周期工作台顶部提醒。
/// 单独成服务：日历服务整类要求日历权限，而看周期工作台的人未必有，这里任一权限即可读，ABP 的特性只能表达「全部满足」。</summary>
[Authorize]
public class HolidayCalendarStatusAppService : AttendanceAppService, IHolidayCalendarStatusAppService
{
    private readonly IHolidayCalendarRepository _calendars;
    private readonly StatutoryCalendarAutoFillManager _autoFill;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IPermissionChecker _permissions;
    private readonly StatutoryHolidayAutoFetchOptions _fetchOptions;

    public HolidayCalendarStatusAppService(IHolidayCalendarRepository calendars, StatutoryCalendarAutoFillManager autoFill,
        ITenantTimeZoneProvider tenantTimeZone, IPermissionChecker permissions, IOptions<StatutoryHolidayAutoFetchOptions> fetchOptions)
    {
        _calendars = calendars;
        _autoFill = autoFill;
        _tenantTimeZone = tenantTimeZone;
        _permissions = permissions;
        _fetchOptions = fetchOptions.Value;
    }

    public virtual async Task<NextYearCalendarStatusDto> GetNextYearStatusAsync()
    {
        await EnsureCanReadAsync();

        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var target = _fetchOptions.TargetYearOf(today);
        // 窗口外不提醒；周期工作台每次打开都会读，不必再查日历与缓存
        if (target is not { } year)
            return new NextYearCalendarStatusDto { Year = today.Year + 1 };

        var calendar = await _calendars.FindDefaultAsync(year, includeDetails: true);
        var cached = await FindCachedStatutoryYearAsync(year);

        return new NextYearCalendarStatusDto
        {
            Year = year,
            InWindow = true,
            YearStarted = today.Year >= year,
            CalendarReady = calendar is { Entries.Count: > 0 },
            ArrangementState = StateOf(cached),
            LastAttemptAtUtc = cached?.LastAttemptAtUtc,
            LastError = cached?.LastError,
            NotFilledReason = cached == null ? CalendarNotFilledReason.None : ReasonOf((await _autoFill.JudgeAsync(cached)).Outcome)
        };
    }

    private async Task EnsureCanReadAsync()
    {
        if (await _permissions.IsGrantedAsync(AttendancePermissions.HolidayCalendars.Default)
            || await _permissions.IsGrantedAsync(AttendancePermissions.Periods.Default))
            return;
        throw new AbpAuthorizationException(code: AbpAuthorizationErrorCodes.GivenPolicyHasNotGrantedWithPolicyName)
            .WithData("PolicyName", $"{AttendancePermissions.HolidayCalendars.Default} | {AttendancePermissions.Periods.Default}");
    }

    /// <summary>只失败过的年份不知道发没发布，按没取到过算，失败原因另行返回。</summary>
    private static StatutoryArrangementState StateOf(StatutoryHolidayYear? cached) => cached switch
    {
        null or { FetchedAtUtc: null } => StatutoryArrangementState.NotFetched,
        { Published: false } => StatutoryArrangementState.NotPublished,
        _ when !cached.HasCompleteArrangement() => StatutoryArrangementState.Incomplete,
        _ => StatutoryArrangementState.Complete
    };

    /// <summary>只说完整安排到手后仍不会自动填入的原因；未发布、不完整由安排状态表达，能填或已填过的不算没填。</summary>
    private static CalendarNotFilledReason ReasonOf(AutoFillOutcome outcome) => outcome switch
    {
        AutoFillOutcome.Disabled => CalendarNotFilledReason.AutoFillOff,
        AutoFillOutcome.SkippedCodeTaken or AutoFillOutcome.SkippedDefaultInactive => CalendarNotFilledReason.DefaultCodeTaken,
        AutoFillOutcome.OtherRegion => CalendarNotFilledReason.OtherRegion,
        _ => CalendarNotFilledReason.None
    };
}

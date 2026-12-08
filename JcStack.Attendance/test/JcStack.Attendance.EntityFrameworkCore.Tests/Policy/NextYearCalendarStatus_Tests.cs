using System;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Policy;

/// <summary>「下一年日历状态」只读缓存与本租户日历：各状态各一例，且读取永远不出网。</summary>
public abstract class NextYearCalendarStatusTestBase : AttendanceEntityFrameworkCoreTestBase
{
    protected static readonly HolidayEntry[] Complete2027 =
    [
        new(new DateOnly(2027, 1, 1), HolidayEntryType.Public, "元旦", HolidayEntrySource.Statutory),
        new(new DateOnly(2027, 2, 20), HolidayEntryType.WorkdayCompensation, "春节", HolidayEntrySource.Statutory),
    ];

    /// <summary>北京时间当天下午，避开按租户时区换算日期时的跨日。</summary>
    protected abstract DateTime NowUtc { get; }

    protected override void AfterAddApplication(IServiceCollection services)
        => services.Replace(ServiceDescriptor.Singleton<IClock>(new FixedTestClock(NowUtc)));

    protected Task SeedCacheAsync(Func<StatutoryHolidayYear, StatutoryHolidayYear> record, int year = 2027, string region = "zh-CN")
        => WithUnitOfWorkAsync(async () => await GetRequiredService<IStatutoryHolidayYearRepository>().InsertAsync(
            record(new StatutoryHolidayYear(Guid.NewGuid(), year, region, "stub"))));

    protected static StatutoryHolidayYear Succeeded(StatutoryHolidayYear record, params HolidayEntry[] entries)
        => record.Succeed(new DateTime(2026, 11, 2, 1, 0, 0, DateTimeKind.Utc), "stub", entries);

    protected async Task<NextYearCalendarStatusDto> GetStatusAsync()
    {
        var status = await GetRequiredService<IHolidayCalendarStatusAppService>().GetNextYearStatusAsync();
        GetRequiredService<RecordingStatutoryHolidayFeed>().Calls.ShouldBe(0);
        return status;
    }
}

public class NextYearCalendarStatus_Tests : NextYearCalendarStatusTestBase
{
    protected override DateTime NowUtc => new(2026, 11, 15, 6, 0, 0, DateTimeKind.Utc);

    private IHolidayCalendarAppService Calendars => GetRequiredService<IHolidayCalendarAppService>();

    private async Task<HolidayCalendarDto> CreateCalendarAsync(string code, bool active, bool makeDefault, params HolidayEntry[] entries)
    {
        var calendar = await Calendars.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = code, Year = 2027, Name = code, IsActive = active });
        if (entries.Length > 0)
        {
            var input = new ReplaceHolidayEntriesDto();
            foreach (var e in entries) input.Entries.Add(new() { Date = e.Date, Type = e.Type, Source = HolidayEntrySource.Manual });
            await Calendars.ReplaceEntriesAsync(calendar.Id, input);
        }
        return makeDefault ? await Calendars.SetDefaultAsync(calendar.Id) : calendar;
    }

    [Fact]
    public async Task Reports_The_Default_Calendar_Ready_Once_It_Has_Entries()
    {
        await SeedCacheAsync(r => Succeeded(r, Complete2027));
        var calendar = await CreateCalendarAsync("HR-2027", active: true, makeDefault: true);

        // 空的默认日历作业下一轮就会填，不是「没能自动填入」
        var empty = await GetStatusAsync();
        empty.CalendarReady.ShouldBeFalse();
        empty.NotFilledReason.ShouldBe(CalendarNotFilledReason.None);

        var input = new ReplaceHolidayEntriesDto();
        foreach (var e in Complete2027) input.Entries.Add(new() { Date = e.Date, Type = e.Type, Source = HolidayEntrySource.Manual });
        await Calendars.ReplaceEntriesAsync(calendar.Id, input);
        var status = await GetStatusAsync();

        status.Year.ShouldBe(2027);
        status.InWindow.ShouldBeTrue();
        status.YearStarted.ShouldBeFalse();
        status.CalendarReady.ShouldBeTrue();
        status.ArrangementState.ShouldBe(StatutoryArrangementState.Complete);
        status.NotFilledReason.ShouldBe(CalendarNotFilledReason.None);
        status.LastAttemptAtUtc.ShouldBe(new DateTime(2026, 11, 2, 1, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Reports_The_Arrangement_State_From_The_Cache()
    {
        var nothing = await GetStatusAsync();
        nothing.CalendarReady.ShouldBeFalse();
        nothing.ArrangementState.ShouldBe(StatutoryArrangementState.NotFetched);
        nothing.LastAttemptAtUtc.ShouldBeNull();
        nothing.LastError.ShouldBeNull();
        nothing.NotFilledReason.ShouldBe(CalendarNotFilledReason.None);

        // 只失败过就不知道发没发布，不能说成「未发布」
        await SeedCacheAsync(r => r.Fail(new DateTime(2026, 11, 3, 1, 0, 0, DateTimeKind.Utc), "timeout"));
        var failed = await GetStatusAsync();
        failed.ArrangementState.ShouldBe(StatutoryArrangementState.NotFetched);
        failed.LastAttemptAtUtc.ShouldBe(new DateTime(2026, 11, 3, 1, 0, 0, DateTimeKind.Utc));
        failed.LastError.ShouldBe("timeout");

        await UpdateCacheAsync(r => Succeeded(r));
        (await GetStatusAsync()).ArrangementState.ShouldBe(StatutoryArrangementState.NotPublished);

        await UpdateCacheAsync(r => Succeeded(r, Complete2027[0]));
        var incomplete = await GetStatusAsync();
        incomplete.ArrangementState.ShouldBe(StatutoryArrangementState.Incomplete);
        incomplete.NotFilledReason.ShouldBe(CalendarNotFilledReason.None);
    }

    private Task UpdateCacheAsync(Func<StatutoryHolidayYear, StatutoryHolidayYear> change) => WithUnitOfWorkAsync(async () =>
    {
        var repository = GetRequiredService<IStatutoryHolidayYearRepository>();
        var record = (await repository.FindAsync(2027, "zh-CN"))!;
        await repository.UpdateAsync(change(record));
    });

    [Fact]
    public async Task Says_Auto_Fill_Is_Off_When_The_Tenant_Switched_It_Off()
    {
        await SeedCacheAsync(r => Succeeded(r, Complete2027));
        await WithUnitOfWorkAsync(() => GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.HolidaysAutoFill, "false"));

        var status = await GetStatusAsync();

        status.ArrangementState.ShouldBe(StatutoryArrangementState.Complete);
        status.CalendarReady.ShouldBeFalse();
        status.NotFilledReason.ShouldBe(CalendarNotFilledReason.AutoFillOff);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Says_The_Default_Code_Is_Taken_By_An_Inactive_Or_Non_Default_Calendar(bool active)
    {
        await SeedCacheAsync(r => Succeeded(r, Complete2027));
        await CreateCalendarAsync(StatutoryCalendarAutoFillManager.DefaultCalendarCode, active, makeDefault: false);

        var status = await GetStatusAsync();

        status.CalendarReady.ShouldBeFalse();
        status.NotFilledReason.ShouldBe(CalendarNotFilledReason.DefaultCodeTaken);
    }

    [Fact]
    public async Task Says_The_Region_Differs_When_The_Only_Arrangement_Is_Of_Another_Region()
    {
        // 作业按宿主法域拉取；租户法域不同的话那份安排不会填进它的日历
        var tenantId = Guid.NewGuid();
        await SeedCacheAsync(r => Succeeded(r, Complete2027));
        await WithUnitOfWorkAsync(() => GetRequiredService<ISettingManager>().SetForTenantAsync(tenantId, AttendanceSettings.HolidayRegion, "en-US"));

        using (GetRequiredService<ICurrentTenant>().Change(tenantId))
        {
            var status = await GetStatusAsync();

            status.ArrangementState.ShouldBe(StatutoryArrangementState.Complete);
            status.NotFilledReason.ShouldBe(CalendarNotFilledReason.OtherRegion);
        }
    }
}

public class NextYearCalendarStatus_OutsideWindow_Tests : NextYearCalendarStatusTestBase
{
    protected override DateTime NowUtc => new(2026, 10, 5, 6, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Is_Outside_The_Window_Before_November()
    {
        var status = await GetStatusAsync();

        status.InWindow.ShouldBeFalse();
        status.Year.ShouldBe(2027);
        status.YearStarted.ShouldBeFalse();
    }
}

public class NextYearCalendarStatus_January_Tests : NextYearCalendarStatusTestBase
{
    protected override DateTime NowUtc => new(2027, 1, 10, 6, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Targets_The_Year_That_Has_Already_Started_In_January()
    {
        var status = await GetStatusAsync();

        status.InWindow.ShouldBeTrue();
        status.Year.ShouldBe(2027);
        status.YearStarted.ShouldBeTrue();
    }
}

public class NextYearCalendarStatus_Permission_Tests : NextYearCalendarStatusTestBase
{
    private string? _granted;

    protected override DateTime NowUtc => new(2026, 11, 15, 6, 0, 0, DateTimeKind.Utc);

    protected override void AfterAddApplication(IServiceCollection services)
    {
        base.AfterAddApplication(services);
        var checker = Substitute.For<IPermissionChecker>();
        checker.IsGrantedAsync(Arg.Any<string>()).Returns(ci => ci.Arg<string>() == _granted);
        services.Replace(ServiceDescriptor.Singleton(checker));
    }

    [Theory]
    [InlineData(AttendancePermissions.Periods.Default)]
    [InlineData(AttendancePermissions.HolidayCalendars.Default)]
    public async Task Is_Readable_With_Either_The_Period_Or_The_Calendar_Permission(string permission)
    {
        // 周期工作台顶部也要显示这条提醒，看周期的人未必有日历权限
        _granted = permission;

        (await GetStatusAsync()).Year.ShouldBe(2027);
    }

    [Fact]
    public async Task Is_Refused_Without_Either_Permission()
    {
        _granted = AttendancePermissions.Employees.Default;

        await Should.ThrowAsync<AbpAuthorizationException>(() => GetRequiredService<IHolidayCalendarStatusAppService>().GetNextYearStatusAsync());
    }
}

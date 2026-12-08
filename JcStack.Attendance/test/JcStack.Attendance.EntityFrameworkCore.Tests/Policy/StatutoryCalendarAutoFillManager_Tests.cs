using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using Shouldly;
using Volo.Abp.SettingManagement;
using Xunit;

namespace JcStack.Attendance.Policy;

/// <summary>用真实仓储跑：「每年一本默认」「建 DEFAULT 撞码」这些约束都落在仓储查询上，替身测不出来。</summary>
public class StatutoryCalendarAutoFillManager_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly StatutoryCalendarAutoFillManager _manager;
    private readonly IHolidayCalendarRepository _calendars;
    private readonly IHolidayCalendarAppService _calendarService;

    public StatutoryCalendarAutoFillManager_Tests()
    {
        _manager = GetRequiredService<StatutoryCalendarAutoFillManager>();
        _calendars = GetRequiredService<IHolidayCalendarRepository>();
        _calendarService = GetRequiredService<IHolidayCalendarAppService>();
    }

    private static readonly HolidayEntry[] Arrangement2027 =
    [
        new(new DateOnly(2027, 1, 1), HolidayEntryType.Public, "元旦", HolidayEntrySource.Statutory),
        new(new DateOnly(2027, 2, 5), HolidayEntryType.RestCompensation, "春节", HolidayEntrySource.Statutory),
        new(new DateOnly(2027, 2, 20), HolidayEntryType.WorkdayCompensation, "春节", HolidayEntrySource.Statutory),
    ];

    private static StatutoryHolidayYear Published(int year, params HolidayEntry[] entries)
        => new StatutoryHolidayYear(Guid.NewGuid(), year, "zh-CN", "stub").Succeed(new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc), "stub", entries);

    private Task<AutoFillResult> FillAsync(StatutoryHolidayYear published) => WithUnitOfWorkAsync(() => _manager.FillAsync(published));

    private Task<HolidayCalendar?> FindDefaultAsync(int year) => WithUnitOfWorkAsync(() => _calendars.FindDefaultAsync(year));

    private async Task<HolidayCalendarDto> CreateDefaultAsync(string code, int year)
    {
        var calendar = await _calendarService.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = code, Year = year, Name = code, IsActive = true });
        return await _calendarService.SetDefaultAsync(calendar.Id);
    }

    [Fact]
    public async Task Creates_The_Default_Calendar_Of_A_Year_That_Has_None_And_Leaves_The_Current_Year_Default_Alone()
    {
        var current = await CreateDefaultAsync("CN-2026", 2026);

        var result = await FillAsync(Published(2027, Arrangement2027));

        result.Outcome.ShouldBe(AutoFillOutcome.Created);
        var created = (await FindDefaultAsync(2027)).ShouldNotBeNull();
        created.Code.ShouldBe("DEFAULT");
        created.IsActive.ShouldBeTrue();
        created.Entries.Select(e => (e.Date, e.Type, e.Source)).ShouldBe(Arrangement2027.Select(e => (e.Date, e.Type, HolidayEntrySource.Statutory)));
        (await FindDefaultAsync(2026)).ShouldNotBeNull().Id.ShouldBe(current.Id);
    }

    [Fact]
    public async Task Fills_An_Empty_Default_Calendar_In_Place_With_The_Statutory_Types_And_Source()
    {
        var calendar = await CreateDefaultAsync("MY-2027", 2027);

        var result = await FillAsync(Published(2027, Arrangement2027));

        result.Outcome.ShouldBe(AutoFillOutcome.Filled);
        var filled = (await FindDefaultAsync(2027)).ShouldNotBeNull();
        filled.Id.ShouldBe(calendar.Id);
        filled.Entries.Select(e => (e.Date, e.Type, e.Source, e.Description))
            .ShouldBe(Arrangement2027.Select(e => (e.Date, e.Type, HolidayEntrySource.Statutory, e.Description)));
    }

    [Fact]
    public async Task Does_Not_Write_A_Default_Calendar_That_Only_Has_Exclusions()
    {
        var calendar = await CreateDefaultAsync("HR-2027", 2027);
        await _calendarService.ReplaceEntriesAsync(calendar.Id, new ReplaceHolidayEntriesDto { Exclusions = { new DateOnly(2027, 1, 1) } });

        var result = await FillAsync(Published(2027, Arrangement2027));

        result.Outcome.ShouldBe(AutoFillOutcome.SkippedNotEmpty);
        var kept = (await FindDefaultAsync(2027)).ShouldNotBeNull();
        kept.Entries.ShouldBeEmpty();
        kept.Exclusions.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Writes_Nothing_Until_The_Arrangement_Is_Complete_And_The_Tenant_Accepts_It()
    {
        (await FillAsync(Published(2027))).Outcome.ShouldBe(AutoFillOutcome.NotPublished);
        // 只有放假日、或只有调休上班日，都算没发布完整
        (await FillAsync(Published(2027, Arrangement2027.Where(e => e.Type != HolidayEntryType.WorkdayCompensation).ToArray()))).Outcome.ShouldBe(AutoFillOutcome.Incomplete);
        (await FillAsync(Published(2027, Arrangement2027.Where(e => e.Type == HolidayEntryType.WorkdayCompensation).ToArray()))).Outcome.ShouldBe(AutoFillOutcome.Incomplete);

        var settings = GetRequiredService<ISettingManager>();
        await WithUnitOfWorkAsync(() => settings.SetGlobalAsync(AttendanceSettings.HolidayRegion, "en-US"));
        (await FillAsync(Published(2027, Arrangement2027))).Outcome.ShouldBe(AutoFillOutcome.OtherRegion);
        await WithUnitOfWorkAsync(() => settings.SetGlobalAsync(AttendanceSettings.HolidayRegion, "zh-CN"));
        await WithUnitOfWorkAsync(() => settings.SetGlobalAsync(AttendanceSettings.HolidaysAutoFill, "false"));
        (await FillAsync(Published(2027, Arrangement2027))).Outcome.ShouldBe(AutoFillOutcome.Disabled);

        (await FindDefaultAsync(2027)).ShouldBeNull();
    }

    [Fact]
    public async Task Rerunning_Leaves_The_Filled_Calendar_As_It_Is()
    {
        (await FillAsync(Published(2027, Arrangement2027))).Outcome.ShouldBe(AutoFillOutcome.Created);

        var again = await FillAsync(Published(2027, Arrangement2027));

        again.Outcome.ShouldBe(AutoFillOutcome.SkippedNotEmpty);
        var all = await WithUnitOfWorkAsync(() => _calendars.GetPagedListAsync(null, 2027, null, 0, 10, null));
        all.ShouldHaveSingleItem().Entries.Count.ShouldBe(Arrangement2027.Length);
    }

    /// <summary>HR 停用了这一年的 DEFAULT 日历，就是不要系统自动管那一年：不论它停用前是不是默认，都不另建一本。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Leaves_The_Year_Alone_When_Its_Default_Coded_Calendar_Was_Deactivated(bool wasDefault)
    {
        var calendar = await _calendarService.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "DEFAULT", Year = 2027, Name = "DEFAULT", IsActive = true });
        if (wasDefault) await _calendarService.SetDefaultAsync(calendar.Id);
        await _calendarService.UpdateAsync(calendar.Id, new CreateUpdateHolidayCalendarDto { Code = calendar.Code, Year = 2027, Name = calendar.Name, IsActive = false });

        var result = await FillAsync(Published(2027, Arrangement2027));

        result.Outcome.ShouldBe(AutoFillOutcome.SkippedDefaultInactive);
        var all = await WithUnitOfWorkAsync(() => _calendars.GetPagedListAsync(null, 2027, null, 0, 10, null));
        all.ShouldHaveSingleItem().Id.ShouldBe(calendar.Id);
    }

    /// <summary>停用的是别的编码的默认日历：那一年没有 DEFAULT 日历，照常新建。</summary>
    [Fact]
    public async Task Creates_The_Default_Calendar_When_Only_A_Differently_Coded_Default_Was_Deactivated()
    {
        var calendar = await CreateDefaultAsync("OFF-2027", 2027);
        await _calendarService.UpdateAsync(calendar.Id, new CreateUpdateHolidayCalendarDto { Code = calendar.Code, Year = 2027, Name = calendar.Name, IsActive = false });

        var result = await FillAsync(Published(2027, Arrangement2027));

        result.Outcome.ShouldBe(AutoFillOutcome.Created);
        (await FindDefaultAsync(2027)).ShouldNotBeNull().Code.ShouldBe("DEFAULT");
    }

    /// <summary>这一年没有默认日历、但 DEFAULT 编码已被一本非默认的启用日历占着：HR 动过这一年，不替他选默认。</summary>
    [Fact]
    public async Task Leaves_The_Year_Alone_When_An_Active_Default_Coded_Calendar_Is_Not_The_Default()
    {
        await _calendarService.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "DEFAULT", Year = 2027, Name = "DEFAULT", IsActive = true });

        var result = await FillAsync(Published(2027, Arrangement2027));

        result.Outcome.ShouldBe(AutoFillOutcome.SkippedCodeTaken);
        (await FindDefaultAsync(2027)).ShouldBeNull();
    }

    /// <summary>时钟冻结在 2026-01-15、地平线 3 个月：填进当年默认日历的日子要按连续段入队重排。</summary>
    [Fact]
    public async Task Filling_Invalidates_The_Schedules_Of_The_Written_Dates()
    {
        await CreateDefaultAsync("CN-2026", 2026);
        var arrangement = new HolidayEntry[]
        {
            new(new DateOnly(2026, 2, 14), HolidayEntryType.WorkdayCompensation, "春节", HolidayEntrySource.Statutory),
            new(new DateOnly(2026, 2, 16), HolidayEntryType.Public, "春节", HolidayEntrySource.Statutory),
            new(new DateOnly(2026, 2, 17), HolidayEntryType.Public, "春节", HolidayEntrySource.Statutory),
        };

        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        (await FillAsync(Published(2026, arrangement))).Outcome.ShouldBe(AutoFillOutcome.Filled);

        capture.Captured.Cast<RegenerateScheduleArgs>().Select(a => (a.From, a.To)).ShouldBe(
        [
            (new DateOnly(2026, 2, 14), new DateOnly(2026, 2, 14)),
            (new DateOnly(2026, 2, 16), new DateOnly(2026, 2, 17)),
        ]);
    }
}

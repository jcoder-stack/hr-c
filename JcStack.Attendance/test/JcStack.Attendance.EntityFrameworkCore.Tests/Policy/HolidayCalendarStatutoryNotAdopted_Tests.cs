using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Settings;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Xunit;

namespace JcStack.Attendance.Policy;

/// <summary>「国家安排已发布、其中有这本默认日历没覆盖到的日期」的只读提示：各个条件各自翻转一次，且读取永远不出网。</summary>
public class HolidayCalendarStatutoryNotAdopted_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly HolidayEntry[] Arrangement = [
        new(new DateOnly(2027, 1, 1), HolidayEntryType.Public, "元旦", HolidayEntrySource.Statutory),
        new(new DateOnly(2027, 2, 20), HolidayEntryType.WorkdayCompensation, "春节", HolidayEntrySource.Statutory),
    ];

    private readonly IHolidayCalendarAppService _service;
    private readonly RecordingStatutoryHolidayFeed _feed;

    public HolidayCalendarStatutoryNotAdopted_Tests()
    {
        _service = GetRequiredService<IHolidayCalendarAppService>();
        _feed = GetRequiredService<RecordingStatutoryHolidayFeed>();
    }

    private Task SeedCacheAsync(int year, string region = "zh-CN", bool published = true) => WithUnitOfWorkAsync(async () =>
        await GetRequiredService<IStatutoryHolidayYearRepository>().InsertAsync(
            new StatutoryHolidayYear(Guid.NewGuid(), year, region, "stub").Succeed(DateTime.UtcNow, "stub", published ? Arrangement : [])));

    private Task<HolidayCalendarDto> CreateCalendarAsync(string code, int year, bool makeDefault, params (DateOnly Date, HolidayEntryType Type, HolidayEntrySource Source)[] entries)
        => CreateCalendarAsync(code, year, makeDefault, [], entries);

    private async Task<HolidayCalendarDto> CreateCalendarAsync(string code, int year, bool makeDefault, DateOnly[] exclusions,
        params (DateOnly Date, HolidayEntryType Type, HolidayEntrySource Source)[] entries)
    {
        var calendar = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = code, Year = year, Name = code, IsActive = true });
        if (entries.Length > 0 || exclusions.Length > 0)
        {
            var input = new ReplaceHolidayEntriesDto();
            foreach (var (date, type, source) in entries) input.Entries.Add(new() { Date = date, Type = type, Source = source });
            input.Exclusions.AddRange(exclusions);
            await _service.ReplaceEntriesAsync(calendar.Id, input);
        }
        return makeDefault ? await _service.SetDefaultAsync(calendar.Id) : calendar;
    }

    private async Task<(bool Detail, bool List)> ReadFlagsAsync(Guid id)
    {
        var detail = (await _service.GetAsync(id)).StatutoryNotAdopted;
        var list = (await _service.GetListAsync(new GetHolidayCalendarListInput())).Items.Single(x => x.Id == id).StatutoryNotAdopted;
        return (detail, list);
    }

    private static readonly (DateOnly, HolidayEntryType, HolidayEntrySource) ManualChange = (new DateOnly(2027, 1, 1), HolidayEntryType.Public, HolidayEntrySource.Manual);

    [Fact]
    public async Task Flags_A_Default_Calendar_Only_While_It_Misses_A_Published_Date()
    {
        await SeedCacheAsync(2027);
        var calendar = await CreateCalendarAsync("HR-2027", 2027, true);
        async Task<(bool, bool)> FlagsAfterAsync(DateOnly[] exclusions, params (DateOnly Date, HolidayEntryType Type, HolidayEntrySource Source)[] entries)
        {
            var input = new ReplaceHolidayEntriesDto();
            foreach (var (date, type, source) in entries) input.Entries.Add(new() { Date = date, Type = type, Source = source });
            input.Exclusions.AddRange(exclusions);
            await _service.ReplaceEntriesAsync(calendar.Id, input);
            return await ReadFlagsAsync(calendar.Id);
        }

        (await ReadFlagsAsync(calendar.Id)).ShouldBe((true, true));
        (await FlagsAfterAsync([], ManualChange)).ShouldBe((true, true));
        (await FlagsAfterAsync([],
            (Arrangement[0].Date, Arrangement[0].Type, HolidayEntrySource.Statutory),
            (new DateOnly(2027, 5, 7), HolidayEntryType.Public, HolidayEntrySource.Manual))).ShouldBe((true, true));
        (await FlagsAfterAsync([],
            (Arrangement[0].Date, Arrangement[0].Type, HolidayEntrySource.Manual),
            (Arrangement[1].Date, Arrangement[1].Type, HolidayEntrySource.Manual))).ShouldBe((false, false));
        // 预填只补缺失日期、跳过排除的日子：类型不同或故意排除的日期，提示了 HR 也消不掉
        (await FlagsAfterAsync([Arrangement[1].Date], (Arrangement[0].Date, HolidayEntryType.RestCompensation, HolidayEntrySource.Manual))).ShouldBe((false, false));

        var nonDefault = await CreateCalendarAsync("NIGHT-2027", 2027, false, ManualChange);
        (await ReadFlagsAsync(nonDefault.Id)).ShouldBe((false, false));
        _feed.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Does_Not_Flag_When_The_Arrangement_Is_Not_Cached_Or_Not_Published()
    {
        var noCache = await CreateCalendarAsync("HR-2027", 2027, true, ManualChange);
        (await ReadFlagsAsync(noCache.Id)).ShouldBe((false, false));

        await SeedCacheAsync(2028, published: false);
        var unpublished = await CreateCalendarAsync("HR-2028", 2028, true, (new DateOnly(2028, 1, 1), HolidayEntryType.Public, HolidayEntrySource.Manual));
        (await ReadFlagsAsync(unpublished.Id)).ShouldBe((false, false));
        _feed.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Does_Not_Flag_When_The_Cached_Arrangement_Is_Of_Another_Region()
    {
        await SeedCacheAsync(2027, region: "en-US");
        var calendar = await CreateCalendarAsync("HR-2027", 2027, true, ManualChange);

        (await ReadFlagsAsync(calendar.Id)).ShouldBe((false, false));
    }

    [Fact]
    public async Task Flags_Per_Year_In_A_List_That_Spans_Years()
    {
        await SeedCacheAsync(2027);
        var flagged = await CreateCalendarAsync("HR-2027", 2027, true, ManualChange);
        var other = await CreateCalendarAsync("HR-2026", 2026, true, (new DateOnly(2026, 1, 1), HolidayEntryType.Public, HolidayEntrySource.Manual));

        var items = (await _service.GetListAsync(new GetHolidayCalendarListInput())).Items.ToDictionary(x => x.Id, x => x.StatutoryNotAdopted);
        items[flagged.Id].ShouldBeTrue();
        items[other.Id].ShouldBeFalse();
        _feed.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task A_Tenant_Region_Spelled_Loosely_Still_Finds_The_Host_Cache()
    {
        var tenantId = Guid.NewGuid();
        await SeedCacheAsync(2027, region: "zh-CN");
        await WithUnitOfWorkAsync(() => GetRequiredService<ISettingManager>().SetForTenantAsync(tenantId, AttendanceSettings.HolidayRegion, "zh-Hans"));

        using (GetRequiredService<ICurrentTenant>().Change(tenantId))
        {
            var calendar = await CreateCalendarAsync("HR-2027", 2027, true, ManualChange);
            (await ReadFlagsAsync(calendar.Id)).ShouldBe((true, true));
        }
    }

    [Fact]
    public async Task The_Recording_Feed_Is_Wired_So_A_Zero_Count_Means_Something()
    {
        await GetRequiredService<StatutoryHolidayFetchManager>().FetchAsync(2027, "zh-CN");

        _feed.Calls.ShouldBe(1);
    }
}

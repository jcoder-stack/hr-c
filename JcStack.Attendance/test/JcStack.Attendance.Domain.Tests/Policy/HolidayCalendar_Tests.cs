using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Policy;

public class HolidayCalendar_Tests
{
    [Fact]
    public void Should_Reject_Entry_Outside_Year()
    {
        var cal = new HolidayCalendar(Guid.NewGuid(), null, "DEFAULT", 2026, "2026 法定");
        var ex = Should.Throw<BusinessException>(() => cal.ReplaceEntries(new[] { (new DateOnly(2027, 1, 1), HolidayEntryType.Public, (string?)"元旦", HolidayEntrySource.Manual) }));
        ex.Code.ShouldBe(AttendanceErrorCodes.HolidayEntryDateOutOfYear);
    }

    [Fact]
    public void Should_Replace_Entries_And_Dedupe_By_Date()
    {
        var cal = new HolidayCalendar(Guid.NewGuid(), null, "DEFAULT", 2026, "2026 法定");
        cal.ReplaceEntries(new[]
        {
            (new DateOnly(2026, 5, 1), HolidayEntryType.Public, (string?)"劳动节", HolidayEntrySource.Manual),
            (new DateOnly(2026, 5, 1), HolidayEntryType.Company, (string?)"重复，后者胜", HolidayEntrySource.Manual),
            (new DateOnly(2026, 4, 25), HolidayEntryType.WorkdayCompensation, (string?)"调班", HolidayEntrySource.Manual),
        });
        cal.Entries.Count.ShouldBe(2);
        cal.FindEntry(new DateOnly(2026, 5, 1))!.Type.ShouldBe(HolidayEntryType.Company);
    }

    /// <summary>业务上排除的日子与还没填的日子分开存，否则预填会把排除的日子当缺失补回来（如端午当天定为上班日）。</summary>
    [Fact]
    public void Should_Keep_Exclusions_Apart_From_Entries_But_Let_An_Entry_Win_For_The_Same_Date()
    {
        var cal = new HolidayCalendar(Guid.NewGuid(), null, "DEFAULT", 2026, "2026 法定");
        cal.ReplaceEntries(
            new[] { (new DateOnly(2026, 6, 19), HolidayEntryType.Public, (string?)"端午", HolidayEntrySource.Statutory) },
            new[] { new DateOnly(2026, 6, 20) });
        cal.Entries.ShouldHaveSingleItem().Date.ShouldBe(new DateOnly(2026, 6, 19));
        cal.Exclusions.ShouldHaveSingleItem().Date.ShouldBe(new DateOnly(2026, 6, 20));

        // 同一天不能既是节假日又被排除：条目说了算
        cal.ReplaceEntries(
            new[] { (new DateOnly(2026, 6, 20), HolidayEntryType.Public, (string?)"端午", HolidayEntrySource.Manual) },
            new[] { new DateOnly(2026, 6, 20) });
        cal.Entries.ShouldHaveSingleItem().Date.ShouldBe(new DateOnly(2026, 6, 20));
        cal.Exclusions.ShouldBeEmpty();
    }

    /// <summary>生成器从不读排除、说明与来源也不进比较键，停用日历又不被加载：这几种改动都不改变这一年怎么排班。</summary>
    [Fact]
    public void Changes_The_Generator_Cannot_See_Should_Not_Invalidate_Schedules()
    {
        var cal = new HolidayCalendar(Guid.NewGuid(), null, "DEFAULT", 2026, "2026 法定");
        cal.ReplaceEntries([], [new DateOnly(2026, 6, 20)]);
        cal.ClearLocalEvents();
        cal.ReplaceEntries([], []);
        cal.GetLocalEvents().ShouldBeEmpty();

        var date = new DateOnly(2026, 5, 1);
        cal.ReplaceEntries([(date, HolidayEntryType.Public, (string?)"劳动节", HolidayEntrySource.Manual)]);
        cal.ClearLocalEvents();
        cal.ReplaceEntries([(date, HolidayEntryType.Public, (string?)"五一", HolidayEntrySource.Statutory)]);
        cal.GetLocalEvents().ShouldBeEmpty();

        var inactive = new HolidayCalendar(Guid.NewGuid(), null, "DEFAULT", 2026, "2026 法定", isActive: false);
        inactive.ReplaceEntries([(date, HolidayEntryType.Public, (string?)null, HolidayEntrySource.Manual)]);
        inactive.GetLocalEvents().ShouldBeEmpty();
    }

    /// <summary>新增、删除、改类型各进改动日期；类型没变的日子不进。</summary>
    [Fact]
    public void Replacing_Entries_Should_Invalidate_Only_The_Dates_Whose_Type_Changed()
    {
        var cal = new HolidayCalendar(Guid.NewGuid(), null, "DEFAULT", 2026, "2026 法定");
        var kept = new DateOnly(2026, 5, 1);
        var removed = new DateOnly(2026, 5, 2);
        var retyped = new DateOnly(2026, 5, 3);
        var added = new DateOnly(2026, 4, 26);
        cal.ReplaceEntries(
        [
            (kept, HolidayEntryType.Public, (string?)null, HolidayEntrySource.Manual),
            (removed, HolidayEntryType.Public, (string?)null, HolidayEntrySource.Manual),
            (retyped, HolidayEntryType.Public, (string?)null, HolidayEntrySource.Manual),
        ]);
        cal.ClearLocalEvents();

        cal.ReplaceEntries(
        [
            (kept, HolidayEntryType.Public, (string?)null, HolidayEntrySource.Manual),
            (retyped, HolidayEntryType.Company, (string?)null, HolidayEntrySource.Manual),
            (added, HolidayEntryType.WorkdayCompensation, (string?)null, HolidayEntrySource.Manual),
        ]);

        var eto = cal.GetLocalEvents().ShouldHaveSingleItem().EventData.ShouldBeOfType<Schedule.ScheduleInvalidatedEto>();
        eto.CalendarYear.ShouldBe(2026);
        eto.Dates.ShouldBe([added, removed, retyped]);
    }

    /// <summary>停用的日历不能当默认：留着标记会占住「每年一本默认」的唯一索引，而查默认只看启用的，旧标记再也清不掉。
    /// 重新启用也不会自动变回默认，要 HR 再设。</summary>
    [Fact]
    public void Deactivating_The_Default_Calendar_Clears_Its_Default_Flag()
    {
        var cal = new HolidayCalendar(Guid.NewGuid(), null, "DEFAULT", 2026, "2026 法定");
        cal.SetDefault(true);

        cal.SetActive(false);
        cal.IsDefault.ShouldBeFalse();

        cal.SetActive(true);
        cal.IsDefault.ShouldBeFalse();
    }
}

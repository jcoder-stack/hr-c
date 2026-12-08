using System;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComPunchDayFilterTests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
    private static IReadOnlySet<DateOnly> Observed(params string[] days) => days.Select(DateOnly.Parse).ToHashSet();

    private static DateTime Utc(string local) => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(DateTime.Parse(local), DateTimeKind.Unspecified), Tz);

    private static WeComPunch Card(string local, string? scheduled = null, string exception = "", string user = "u1")
        => new(user, 1, "组", "上班打卡", exception, Utc(local), scheduled == null ? null : Utc(scheduled));

    private static WeComDayRule Row(string date, string user = "u1", params WeComShiftSegment[] segments)
        => new(user, Utc(date + " 00:00"), "组", segments);

    private static readonly WeComShiftSegment NightShift = new(20 * 3600, 32 * 3600);

    [Fact]
    public void All_Cards_Of_A_Reported_Day_Are_Kept()
    {
        var cards = new[] { Card("2026-10-30 08:00"), Card("2026-10-30 12:00"), Card("2026-10-30 13:30"), Card("2026-10-30 17:30") };

        var r = WeComPunchDayFilter.Select(cards, new[] { Row("2026-10-30") }, Observed(), Tz);

        r.Kept.Count.ShouldBe(4);
        r.Unreported.ShouldBeEmpty();
    }

    [Fact]
    public void Cards_Of_A_Past_Day_Without_A_Row_Are_Listed_And_Not_Kept()
    {
        var r = WeComPunchDayFilter.Select(new[] { Card("2026-10-31 08:48") }, new[] { Row("2026-10-30") }, Observed("2026-10-31"), Tz);

        r.Kept.ShouldBeEmpty();
        var day = r.Unreported.ShouldHaveSingleItem();
        (day.UserId, day.Day).ShouldBe(("u1", new DateOnly(2026, 10, 31)));
        day.PunchesLocal.ShouldBe(new[] { new DateTime(2026, 10, 31, 8, 48, 0) });
    }

    [Fact]
    public void Another_Persons_Row_Does_Not_Count()
    {
        var r = WeComPunchDayFilter.Select(new[] { Card("2026-10-31 08:48") }, new[] { Row("2026-10-31", "u2") }, Observed("2026-10-31"), Tz);

        r.Kept.ShouldBeEmpty();
        r.Unreported.Count.ShouldBe(1);
    }

    [Fact]
    public void Night_Shift_Off_Card_Follows_The_Previous_Days_Row()
    {
        var off = Card("2026-10-01 08:02", scheduled: "2026-10-01 08:00");

        var r = WeComPunchDayFilter.Select(new[] { off }, new[] { Row("2026-09-30", "u1", NightShift) }, Observed(), Tz);

        r.Kept.ShouldBe(new[] { off });
        r.Unreported.ShouldBeEmpty();
    }

    [Fact]
    public void Morning_Card_Is_Not_Taken_By_A_Previous_Day_Without_A_Night_Shift()
    {
        var card = Card("2026-10-01 08:00", scheduled: "2026-10-01 08:00");

        var r = WeComPunchDayFilter.Select(new[] { card }, new[] { Row("2026-09-30", "u1", new WeComShiftSegment(8 * 3600, 17 * 3600)) }, Observed("2026-09-30", "2026-10-01"), Tz);

        r.Kept.ShouldBeEmpty();
        r.Unreported.Single().Day.ShouldBe(new DateOnly(2026, 10, 1));
    }

    [Fact]
    public void Cards_Of_A_Day_Nobody_Has_A_Report_For_Are_Kept_And_Not_Reported()
    {
        var r = WeComPunchDayFilter.Select(new[] { Card("2026-11-05 08:00"), Card("2026-11-05 18:01") }, new[] { Row("2026-11-04") }, Observed("2026-11-04"), Tz);

        r.Kept.Count.ShouldBe(2);
        r.Unreported.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unpunched_Placeholder_Is_Dropped_But_Not_Counted_As_A_Card(bool reportGenerated)
    {
        var observed = reportGenerated ? Observed("2026-10-31") : Observed();
        var r = WeComPunchDayFilter.Select(new[] { Card("2026-10-31 17:30", exception: "未打卡") }, Array.Empty<WeComDayRule>(), observed, Tz);

        r.Kept.ShouldBeEmpty();
        r.Unreported.ShouldBeEmpty();
    }
}

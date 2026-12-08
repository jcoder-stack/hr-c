using System;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Policy;

public class ShiftVersion_Tests
{
    private static ShiftRules Rules(string name, double startHour = 8) => new(
        name, ShiftType.Fixed, new[] { new CheckInSegment(0, TimeSpan.FromHours(startHour), TimeSpan.FromHours(startHour + 9)) },
        5, 5, null, null, null, null, TimeSpan.FromHours(startHour + 4), TimeSpan.FromHours(startHour + 5), null, null, null);

    private static Shift ShiftWithTimeline(params (string From, ShiftRules Rules)[] entries)
    {
        var s = Shift.CreateFree(Guid.NewGuid(), null, "S-V", "初始");
        s.ReplaceTimeline(entries.Select(e => ((DateOnly?)DateOnly.Parse(e.From), e.Rules)).ToList());
        return s;
    }

    [Theory]
    [InlineData("2026-10-05", "08:00")]
    [InlineData("2026-10-31", "08:00")]
    [InlineData("2026-11-01", "08:30")]
    [InlineData("2026-12-15", "08:30")]
    [InlineData("2026-09-01", "08:00")]   // 早于第一版：用第一版
    public void AsOf_picks_version_by_date(string date, string expectedStart)
    {
        var s = ShiftWithTimeline(("2026-10-01", Rules("v1", 8)), ("2026-11-01", Rules("v2", 8.5)));
        s.AsOf(DateOnly.Parse(date)).FirstSegmentStart.ShouldBe(TimeSpan.Parse(expectedStart));
    }

    [Fact]
    public void Root_is_latest_after_insert_in_middle()
    {
        var s = ShiftWithTimeline(("2026-10-01", Rules("v1", 8)), ("2026-11-01", Rules("v3", 9)));
        s.ReplaceTimeline(s.Timeline().Append((new DateOnly(2026, 10, 20), Rules("v2", 8.5))).ToList());

        s.Name.ShouldBe("v3");
        s.RulesEffectiveFrom.ShouldBe(new DateOnly(2026, 11, 1));
        s.AsOf(new DateOnly(2026, 10, 25)).Name.ShouldBe("v2");
        s.Versions.Select(v => v.EffectiveFrom).ShouldBe(new DateOnly?[] { new(2026, 10, 1), new(2026, 10, 20) });
    }

    [Fact]
    public void Older_version_view_computes_from_its_rules_and_refuses_changes()
    {
        var s = ShiftWithTimeline(("2026-10-01", Rules("v1", 8)), ("2026-11-01", Rules("v2", 10)));
        var view = s.AsOf(new DateOnly(2026, 10, 5));

        view.Id.ShouldBe(s.Id);
        view.Code.ShouldBe("S-V");
        (view.LastSegmentEnd, view.NetWorkMinutes, view.OnSiteSpanMinutes).ShouldBe((TimeSpan.FromHours(17), 480, 540));
        s.AsOf(new DateOnly(2026, 10, 20)).ShouldBeSameAs(view);
        Should.Throw<InvalidOperationException>(() => view.SetName("改名"));
        Should.Throw<InvalidOperationException>(() => view.SetLunch(null, null));
        s.AsOf(new DateOnly(2026, 11, 5)).ShouldBeSameAs(s);
    }

    [Fact]
    public void Rest_breaks_apply_only_from_the_version_that_has_them()
    {
        var withBreak = Rules("v2") with { RestBreaks = new[] { new ShiftRestBreak(TimeSpan.FromHours(10), TimeSpan.FromMinutes(610)) } };
        var s = ShiftWithTimeline(("2026-10-01", Rules("v1")), ("2026-11-25", withBreak));

        (s.AsOf(new DateOnly(2026, 11, 24)).NetWorkMinutes, s.AsOf(new DateOnly(2026, 11, 25)).NetWorkMinutes).ShouldBe((480, 470));
        (withBreak == Rules("v2"), withBreak.SameSchedule(Rules("v2"))).ShouldBe((false, false));
    }

    [Fact]
    public void Rest_breaks_are_refused_outside_fixed_shifts()
    {
        var flexible = new ShiftRules("弹性", ShiftType.Flexible, Array.Empty<CheckInSegment>(), 0, 0, 2, TimeSpan.FromHours(8), TimeSpan.FromHours(9), 480, null, null, null, null, null)
            { RestBreaks = new[] { new ShiftRestBreak(TimeSpan.FromHours(10), TimeSpan.FromMinutes(610)) } };

        Should.Throw<BusinessException>(() => ShiftWithTimeline(("2026-10-01", flexible))).Data["Reason"].ShouldBe("BreakNotFixed");
    }

    [Fact]
    public void Timeline_must_have_entries_with_distinct_dates_and_only_first_open_ended()
    {
        var s = ShiftWithTimeline(("2026-10-01", Rules("v1")));

        Should.Throw<ArgumentException>(() => s.ReplaceTimeline(Array.Empty<(DateOnly?, ShiftRules)>()));
        Should.Throw<ArgumentException>(() => s.ReplaceTimeline(s.Timeline().Append((new DateOnly(2026, 10, 1), Rules("dup"))).ToList()));
        Should.Throw<ArgumentException>(() => s.ReplaceTimeline(new (DateOnly?, ShiftRules)[] { (null, Rules("a")), (null, Rules("b")) }));
        s.Name.ShouldBe("v1");
    }

    [Fact]
    public void Invalid_entry_leaves_shift_unchanged()
    {
        var s = ShiftWithTimeline(("2026-10-01", Rules("v1")));
        var overlapping = Rules("v2") with { Segments = new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(12)), new CheckInSegment(1, TimeSpan.FromHours(11), TimeSpan.FromHours(17)) } };

        Should.Throw<BusinessException>(() => s.ReplaceTimeline(s.Timeline().Append((new DateOnly(2026, 11, 1), overlapping)).ToList()))
            .Code.ShouldBe(AttendanceErrorCodes.ShiftSegmentsInvalid);
        s.Name.ShouldBe("v1");
        s.Versions.ShouldBeEmpty();
        s.RulesEffectiveFrom.ShouldBe(new DateOnly(2026, 10, 1));
    }
}

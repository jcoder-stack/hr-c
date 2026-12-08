using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>考勤组换了一版规则、组用的日历在这天调休上班或放假、法定放假而日历没标。</summary>
public class IssueTrendMarkers_Tests
{
    private static readonly DateOnly October1 = new(2026, 10, 1);
    private static readonly DateOnly October31 = new(2026, 10, 31);

    private static AttendanceGroup Group(string? calendarCode = null)
    {
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G", "G", WorkPattern.Weekly(Guid.NewGuid(), new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }), Array.Empty<OvertimeRule>());
        if (calendarCode != null) group.SetHolidayCalendarCode(calendarCode);
        return group;
    }

    private static List<IssueTrendMarker> Build(AttendanceGroup group, HolidayCalendar? calendar = null, HolidayCalendar? defaultCalendar = null, params DateOnly[] statutoryRest)
        => IssueTrendMarkers.Build(new[] { group }, new Dictionary<Guid, Shift>(),
            new Dictionary<int, IReadOnlyDictionary<string, HolidayCalendar>> { [2026] = calendar == null ? new Dictionary<string, HolidayCalendar>() : new Dictionary<string, HolidayCalendar> { [calendar.Code] = calendar } },
            new Dictionary<int, HolidayCalendar?> { [2026] = defaultCalendar }, statutoryRest.ToHashSet(), October1, October31);

    [Theory]
    [InlineData("2026-10-20", true)]
    [InlineData("2026-09-25", false)]
    [InlineData("2026-08-20", false)]
    [InlineData("2026-11-02", false)]
    public void Group_rule_change_is_marked_only_within_the_range(string effective, bool marked)
    {
        var group = Group();
        var rules = group.CurrentRules();
        group.ReplaceTimeline(new List<(DateOnly?, AttendanceGroupRules)> { (null, rules), (DateOnly.Parse(effective), rules with { MakeupDeadlineHours = 48 }) });

        var markers = Build(group).Where(m => m.Kind == IssueTrendMarkerKind.GroupRules).ToList();

        markers.Any(m => m.Date == DateOnly.Parse(effective) && m.AttendanceGroupId == group.Id).ShouldBe(marked);
    }

    [Fact]
    public void Calendar_marks_come_from_the_group_calendar_or_the_default_when_none()
    {
        var own = new HolidayCalendar(Guid.NewGuid(), null, "PLANT", 2026, "工厂日历");
        own.ReplaceEntries(new[] { (new DateOnly(2026, 10, 10), HolidayEntryType.WorkdayCompensation, (string?)"调休上班", HolidayEntrySource.Manual) });
        var fallback = new HolidayCalendar(Guid.NewGuid(), null, "DEFAULT", 2026, "法定日历");
        fallback.ReplaceEntries(new[] { (new DateOnly(2026, 10, 1), HolidayEntryType.Public, (string?)"国庆", HolidayEntrySource.Manual) });

        var withOwn = Build(Group("PLANT"), own, fallback);
        var withDefault = Build(Group(), own, fallback);

        withOwn.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            m => m.Date.ShouldBe(new DateOnly(2026, 10, 10)), m => m.Kind.ShouldBe(IssueTrendMarkerKind.MakeupWorkday), m => m.Name.ShouldBe("工厂日历"));
        withDefault.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            m => m.Date.ShouldBe(October1), m => m.Kind.ShouldBe(IssueTrendMarkerKind.Holiday));
    }

    [Fact]
    public void Statutory_rest_day_is_listed_only_when_the_group_calendar_has_no_entry()
    {
        var calendar = new HolidayCalendar(Guid.NewGuid(), null, "DEFAULT", 2026, "公司日历");
        calendar.ReplaceEntries(new[] { (October1, HolidayEntryType.Public, (string?)"国庆", HolidayEntrySource.Manual) });
        var october6 = new DateOnly(2026, 10, 6);

        var markers = Build(Group(), null, calendar, October1, october6);

        markers.Where(m => m.Kind == IssueTrendMarkerKind.StatutoryRestNotInCalendar).Select(m => m.Date).ShouldBe(new[] { october6 });
    }
}

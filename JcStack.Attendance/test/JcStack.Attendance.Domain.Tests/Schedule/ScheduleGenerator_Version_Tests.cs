using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Timing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ScheduleGenerator_Version_Tests
{
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static readonly DateOnly VersionChange = new(2026, 11, 1);
    private static readonly DateOnly OctoberTuesday = new(2026, 10, 27);
    private static readonly DateOnly NovemberMonday = new(2026, 11, 2);
    private static readonly DayOfWeek[] Weekend = { DayOfWeek.Saturday, DayOfWeek.Sunday };

    private static Shift FixedShift(string code, double startHour)
        => Shift.CreateFixed(Guid.NewGuid(), null, code, code, new[] { new CheckInSegment(0, TimeSpan.FromHours(startHour), TimeSpan.FromHours(startHour + 9)) }, 0, 0);

    /// <summary>11-01 起上班时刻从 08:00 改到 08:30 的班次。</summary>
    private static Shift ShiftMovedLater()
    {
        var shift = FixedShift("DAY", 8);
        var later = shift.CurrentRules() with { Segments = new[] { new CheckInSegment(0, TimeSpan.FromHours(8.5), TimeSpan.FromHours(17.5)) } };
        shift.ReplaceTimeline(new List<(DateOnly?, ShiftRules)> { (null, shift.CurrentRules()), (VersionChange, later) });
        return shift;
    }

    /// <summary>11-01 起换成新一版规则的组；旧版本就是建组时的规则。</summary>
    private static AttendanceGroup GroupChangedOn(WorkPattern oldPattern, Func<AttendanceGroupRules, AttendanceGroupRules> newRules, string? oldCalendar = null)
    {
        var g = new AttendanceGroup(Guid.NewGuid(), null, "AG-V", "组", oldPattern, Array.Empty<OvertimeRule>());
        g.SetHolidayCalendarCode(oldCalendar);
        var old = g.CurrentRules();
        g.ReplaceTimeline(new List<(DateOnly?, AttendanceGroupRules)> { (null, old), (VersionChange, newRules(old)) });
        return g;
    }

    private static ScheduleInput Input(DateOnly date, AttendanceGroup group, IEnumerable<Shift> shifts, IEnumerable<HolidayCalendar>? calendars = null)
        => new(Emp, date,
            new[] { new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null) },
            null, new List<ScheduleOverride>(), new List<ScheduleOverride>(),
            new Dictionary<Guid, AttendanceGroup> { [group.Id] = group }, shifts.ToDictionary(s => s.Id),
            (calendars ?? Array.Empty<HolidayCalendar>()).ToDictionary(c => c.Code), null, Tz, 4);

    [Theory]
    [InlineData("2026-10-27", "08:00")]
    [InlineData("2026-11-02", "08:30")]
    public void Resolve_uses_group_and_shift_version_of_the_day(string date, string expectedStart)
    {
        var shift = ShiftMovedLater();
        // 组的新版本把周六也排成工作日，两天都是工作日，取的都是同一个班次
        var group = GroupChangedOn(WorkPattern.Weekly(shift.Id, Weekend), r => r with { WorkPattern = WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Sunday }) });
        var day = DateOnly.Parse(date);

        var d = ScheduleGenerator.Resolve(Input(day, group, new[] { shift }))!;

        d.ShiftId.ShouldBe(shift.Id);
        d.WindowStartUtc.ShouldBe(LocalTime.ToUtc(day, TimeSpan.Parse(expectedStart) - TimeSpan.FromHours(4), Tz));
    }

    [Fact]
    public void Resolve_uses_old_pattern_shift_before_version_change()
    {
        var a = FixedShift("A", 8);
        var b = FixedShift("B", 9);
        var group = GroupChangedOn(WorkPattern.Weekly(a.Id, Weekend), r => r with { WorkPattern = WorkPattern.Weekly(b.Id, Weekend) });

        ScheduleGenerator.Resolve(Input(OctoberTuesday, group, new[] { a, b }))!.ShiftId.ShouldBe(a.Id);
        ScheduleGenerator.Resolve(Input(NovemberMonday, group, new[] { a, b }))!.ShiftId.ShouldBe(b.Id);
    }

    [Fact]
    public void Resolve_uses_holiday_calendar_of_the_version_of_the_day()
    {
        var a = FixedShift("A", 8);
        var old = new HolidayCalendar(Guid.NewGuid(), null, "OLD", 2026, "旧日历");
        old.ReplaceEntries(new[] { (OctoberTuesday, HolidayEntryType.Company, (string?)null, HolidayEntrySource.Manual) });
        var group = GroupChangedOn(WorkPattern.Weekly(a.Id, Weekend), r => r with { HolidayCalendarCode = null }, oldCalendar: "OLD");

        ScheduleGenerator.Resolve(Input(OctoberTuesday, group, new[] { a }, new[] { old }))!.Kind.ShouldBe(DayKind.CompanyHoliday);
    }
}

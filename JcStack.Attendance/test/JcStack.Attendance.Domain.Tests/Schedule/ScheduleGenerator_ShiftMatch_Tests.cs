using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ScheduleGenerator_ShiftMatch_Tests
{
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static readonly Shift D4 = Shift.CreateFixed(Guid.NewGuid(), null, "D4", "白班",
        new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(11, 40, 0)), new CheckInSegment(1, new TimeSpan(13, 10, 0), new TimeSpan(17, 30, 0)) }, 0, 0);
    private static readonly Shift N = Shift.CreateFixed(Guid.NewGuid(), null, "N", "晚班",
        new[] { new CheckInSegment(0, TimeSpan.FromHours(20), TimeSpan.FromHours(26)), new CheckInSegment(1, TimeSpan.FromHours(28), TimeSpan.FromHours(32)) }, 0, 0);
    private static readonly OvertimeRule[] Rules = 
    {
        new(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, null),
        new(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, null),
        new(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, null)
    };

    // 2026-07-14 周二；07-18 周六；07-19 周日
    private static readonly DateOnly Tue = new(2026, 7, 14);
    private static readonly DateOnly Sat = new(2026, 7, 18);
    private static readonly DateOnly Sun = new(2026, 7, 19);

    private static ShiftMatch Match() => ShiftMatch.Create(new[]
    {
        new ShiftMatchCandidate(D4.Id, TimeSpan.FromHours(4), TimeSpan.FromHours(14)),
        new ShiftMatchCandidate(N.Id, TimeSpan.FromHours(14), TimeSpan.FromHours(28))
    });

    private static AttendanceGroup Group(WorkPattern? pattern = null, bool withMatch = true)
    {
        var g = new AttendanceGroup(Guid.NewGuid(), null, "G" + Guid.NewGuid().ToString("N")[..6], "组",
            pattern ?? WorkPattern.Weekly(D4.Id, new[] { DayOfWeek.Sunday }), Rules);
        if (withMatch) g.SetShiftMatch(Match());
        return g;
    }

    private static MatchEvidence M1(DateOnly d) => Punch(d, 7, 55);
    private static MatchEvidence M2(DateOnly d) => Punch(d, 19, 50);
    private static MatchEvidence Punch(DateOnly d, int h, int m) => new(new[] { new MatchCheckIn(d.ToDateTime(new TimeOnly(h, m)), false) }, Array.Empty<MatchRequest>());

    private static ScheduleInput Input(DateOnly date, AttendanceGroup group, MatchEvidence? evidence, HolidayCalendar? cal = null,
        ScheduleOverride? empOv = null, ScheduleOverride? grpOv = null)
        => new(Emp, date,
            new[] { new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null, null) },
            null, empOv == null ? new List<ScheduleOverride>() : new List<ScheduleOverride> { empOv },
            grpOv == null ? new List<ScheduleOverride>() : new List<ScheduleOverride> { grpOv },
            new Dictionary<Guid, AttendanceGroup> { [group.Id] = group }, new Dictionary<Guid, Shift> { [D4.Id] = D4, [N.Id] = N },
            new Dictionary<string, HolidayCalendar>(), cal, Tz, 4, evidence);

    private static HolidayCalendar Cal(DateOnly d, HolidayEntryType t)
    { var c = new HolidayCalendar(Guid.NewGuid(), null, "DEFAULT", 2026, "2026"); c.ReplaceEntries(new[] { (d, t, (string?)null, HolidayEntrySource.Manual) }); return c; }

    private static ScheduleOverride Ov(ScheduleOverrideScope scope, Guid target, DateOnly d, ScheduleOverrideKind kind, Guid? shift)
        => new(Guid.NewGuid(), null, scope, target, d, kind, shift, null);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Workdays_Are_Matched(bool day)
    {
        var d = ScheduleGenerator.Resolve(Input(Tue, Group(), day ? M1(Tue) : M2(Tue)))!;
        var expected = day ? D4 : N;
        d.Kind.ShouldBe(DayKind.ScheduledWorkday);
        d.ShiftId.ShouldBe(expected.Id);
        d.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        var (s, e) = ScheduleGenerator.Window(Tue, expected, Tz, 4);
        d.WindowStartUtc.ShouldBe(s);
        d.WindowEndUtc.ShouldBe(e);
    }

    [Fact] public void No_Evidence_Is_Pending_On_The_Default_Shift()
    {
        var d = ScheduleGenerator.Resolve(Input(Tue, Group(), null))!;
        d.ShiftId.ShouldBe(D4.Id);
        d.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchPending);
    }

    [Fact] public void O1_Employee_Override_With_Explicit_Shift_Is_Not_Matched()
    {
        var g = Group();
        var d = ScheduleGenerator.Resolve(Input(Tue, g, M1(Tue), empOv: Ov(ScheduleOverrideScope.Employee, Emp, Tue, ScheduleOverrideKind.ScheduledWorkday, N.Id)))!;
        d.ShiftId.ShouldBe(N.Id); d.DecidedBy.ShouldBe(ScheduleDecidedBy.EmployeeOverride);
    }

    [Fact] public void O2_Group_Override_With_Explicit_Shift_Is_Not_Matched()
    {
        var g = Group();
        var d = ScheduleGenerator.Resolve(Input(Tue, g, M2(Tue), grpOv: Ov(ScheduleOverrideScope.AttendanceGroup, g.Id, Tue, ScheduleOverrideKind.ScheduledWorkday, D4.Id)))!;
        d.ShiftId.ShouldBe(D4.Id); d.DecidedBy.ShouldBe(ScheduleDecidedBy.GroupOverride);
    }

    [Fact] public void O3_Workday_Override_Without_Shift_Is_Matched()
    {
        var d = ScheduleGenerator.Resolve(Input(Tue, Group(), M2(Tue), empOv: Ov(ScheduleOverrideScope.Employee, Emp, Tue, ScheduleOverrideKind.ScheduledWorkday, null)))!;
        d.ShiftId.ShouldBe(N.Id); d.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
    }

    [Fact] public void O4_Rest_Override_Stays_Rest()
    {
        var d = ScheduleGenerator.Resolve(Input(Tue, Group(), M1(Tue), empOv: Ov(ScheduleOverrideScope.Employee, Emp, Tue, ScheduleOverrideKind.RestDay, null)))!;
        d.Kind.ShouldBe(DayKind.RestDay);
    }

    [Fact] public void H1_Pattern_Rest_Day_Is_Not_Matched()
    {
        var d = ScheduleGenerator.Resolve(Input(Sun, Group(), M2(Sun)))!;
        d.Kind.ShouldBe(DayKind.RestDay); d.DecidedBy.ShouldBe(ScheduleDecidedBy.Pattern);
    }

    [Fact] public void H2_Public_Holiday_Is_Not_Matched()
    {
        var d = ScheduleGenerator.Resolve(Input(Tue, Group(), M2(Tue), Cal(Tue, HolidayEntryType.Public)))!;
        d.Kind.ShouldBe(DayKind.PublicHoliday);
    }

    [Fact] public void H3_Workday_Compensation_Is_Matched()
    {
        var d = ScheduleGenerator.Resolve(Input(Sun, Group(), M2(Sun), Cal(Sun, HolidayEntryType.WorkdayCompensation)))!;
        d.Kind.ShouldBe(DayKind.ScheduledWorkday); d.ShiftId.ShouldBe(N.Id); d.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
    }

    [Fact] public void H4_Alternating_Weeks_Only_Match_On_Work_Weeks()
    {
        var g = Group(WorkPattern.AlternatingWeekly(D4.Id, new[] { DayOfWeek.Sunday }, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }, new DateOnly(2026, 7, 13)));
        var bigWeekSat = ScheduleGenerator.Resolve(Input(Sat, g, M2(Sat)))!;
        bigWeekSat.ShiftId.ShouldBe(N.Id); bigWeekSat.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        var smallWeekSat = Sat.AddDays(7);
        ScheduleGenerator.Resolve(Input(smallWeekSat, g, M2(smallWeekSat)))!.Kind.ShouldBe(DayKind.RestDay);
    }

    [Fact] public void Group_Without_ShiftMatch_Is_Unchanged()
    {
        var d = ScheduleGenerator.Resolve(Input(Tue, Group(withMatch: false), M2(Tue)))!;
        d.ShiftId.ShouldBe(D4.Id); d.DecidedBy.ShouldBe(ScheduleDecidedBy.Pattern);
    }

    [Fact] public void Removing_ShiftMatch_Reverts_To_Pattern()
    {
        var g = Group();
        ScheduleGenerator.Resolve(Input(Tue, g, M2(Tue)))!.ShiftId.ShouldBe(N.Id);
        g.SetShiftMatch(null);
        var d = ScheduleGenerator.Resolve(Input(Tue, g, M2(Tue)))!;
        d.ShiftId.ShouldBe(D4.Id); d.DecidedBy.ShouldBe(ScheduleDecidedBy.Pattern);
    }
}

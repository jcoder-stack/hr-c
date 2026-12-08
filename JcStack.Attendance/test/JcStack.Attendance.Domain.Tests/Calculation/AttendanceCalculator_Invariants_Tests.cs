using System;
using System.Linq;
using System.Text.Json;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

public static class Invariants
{
    public static void Check(CalculationInput input, DayResult r)
    {
        var scheduled = r.Figures.ScheduledMinutes;
        r.Figures.TotalWorkMinutes.ShouldBeLessThanOrEqualTo(scheduled);
        r.Figures.AbsentMinutes.ShouldBeLessThanOrEqualTo(scheduled);
        var th = input.Shift == null ? null : AbsenceThresholds.From(input.Group, input.Shift);
        foreach (var s in r.Segments)
        {
            (s.LateMinutes > 0).ShouldBe(s.Flags.HasFlag(AttendanceIssueFlags.Late));
            (s.EarlyLeaveMinutes > 0).ShouldBe(s.Flags.HasFlag(AttendanceIssueFlags.EarlyLeave));
            if (s.Flags.HasFlag(AttendanceIssueFlags.Late)) { s.ArrivalDelayMinutes.ShouldBeGreaterThan(th!.LateToleranceMinutes); if (th.LateGrace.HasValue) s.ArrivalDelayMinutes.ShouldBeLessThanOrEqualTo(th.LateGrace.Value); }
            if (s.Flags.HasFlag(AttendanceIssueFlags.EarlyLeave) && th!.EarlyGrace.HasValue) s.DepartureAdvanceMinutes.ShouldBeLessThanOrEqualTo(th.EarlyGrace.Value);
        }
        // 套用豁免后标志与分钟被刻意清掉，下面的一致性不再成立；原算值另有用例断言
        if (r.RawFigures != null) return;
        var union = r.Segments.Aggregate(AttendanceIssueFlags.None, (f, s) => f | s.Flags) | (r.Figures.AbsentMinutes > 0 ? AttendanceIssueFlags.Absent : AttendanceIssueFlags.None);
        if (input.Group?.GenerateIssues == false) r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        // 班次与打卡不符是整天的结论，不落在段上
        else (r.Figures.IssueFlags & ~AttendanceIssueFlags.ShiftMismatch).ShouldBe(union);
        (r.Figures.LateMinutes > 0).ShouldBe(r.Segments.Any(s => s.LateMinutes > 0));
    }
}

public class AttendanceCalculator_Invariants_Tests
{
    private static string Json(DayResult r) => JsonSerializer.Serialize(r);

    [Fact] public void E9_Requests_Across_Days_Count_Only_Each_Days_Share()
    {
        For(FX4()).LeaveHourly(Utc("14:00", Day.AddDays(-1)), Utc("10:00", Day.AddDays(1))).Run().AppliedRequests.Single().RawMinutes.ShouldBe(480);

        var d4 = Day.AddDays(-1); var d6 = Day.AddDays(1);
        For(FX4()).OnDate(d4).Trip(d4, DayPart.Afternoon, d6, DayPart.Morning).Punches("08:00", "11:50").Run().AppliedRequests.Single().RawMinutes.ShouldBe(250);
        For(FX4()).Trip(d4, DayPart.Afternoon, d6, DayPart.Morning).Run().AppliedRequests.Single().RawMinutes.ShouldBe(480);
        For(FX4()).OnDate(d6).Trip(d4, DayPart.Afternoon, d6, DayPart.Morning).Punches("13:20", "17:30").Run().AppliedRequests.Single().RawMinutes.ShouldBe(230);
    }

    [Fact] public void E16_On_A_Rest_Day_Only_A_Calendar_Days_Leave_Counts()
    {
        var calendar = For(FX4()).AsKind(DayKind.RestDay).Rule(LeaveType.Annual, new LeaveRule(FixturePolicy, LeaveDurationBasis.CalendarDays)).LeaveHalfDay(Day, DayPart.Morning, Day, DayPart.Afternoon, LeaveType.Annual).Run();
        calendar.Segments.ShouldBeEmpty(); calendar.AppliedRequests.Single().EffectiveMinutes.ShouldBe(480); calendar.Figures.LeaveMinutes.ShouldBe(480);

        For(FX4()).AsKind(DayKind.RestDay).LeaveHalfDay(Day, DayPart.Morning, Day, DayPart.Afternoon).Run().AppliedRequests.ShouldBeEmpty();
        var others = For(FX4()).AsKind(DayKind.RestDay).Outing("10:00", "12:00").TripWholeDay().Run();
        others.AppliedRequests.ShouldBeEmpty(); others.Figures.OutingMinutes.ShouldBe(0); others.Figures.BusinessTripMinutes.ShouldBe(0);
    }

    [Fact] public void E20_Missing_Policy_On_Flexible_Shift_Does_Not_Deduct_Lunch()
    {
        // 扣午休是扣减类参数，没有配置就不扣：弹性班 11:00–14:00 请假跨过 12:00–13:30 午休仍按 180 分钟计
        var r = For(FLR()).Rule(LeaveType.Other, null).Leave("11:00", "14:00", LeaveType.Other).Punches("08:00", "17:30").Run();
        r.AppliedRequests.Single().EffectiveMinutes.ShouldBe(180);
    }
    [Fact] public void E19_Missing_Group_Records_Late_Without_Absence_And_Warns()
    {
        // 组被删后没有判罚口径：迟到 69 分钟照记，不折旷工，并在当天结果上留痕
        var r = For(FX4()).NoGroup().Punches("09:09", "11:50", "13:20", "17:30").Run();
        r.Figures.LateMinutes.ShouldBe(69); r.Figures.AbsentMinutes.ShouldBe(0); r.Warnings.ShouldContain(w => w.Code == WarningCodes.GroupMissing);
    }
    [Fact] public void E29_Missing_Outing_Policy_Counts_Raw_Minutes_And_Warns()
    {
        // 外出没有配置口径就没有取整规则：原样计入并留痕，不套用夹具的口径
        var r = For(FX4()).OutingPolicy(null).Outing("14:00", "16:00").Punches("08:00", "11:50", "13:20", "17:30").Run();
        r.AppliedRequests.Single().EffectiveMinutes.ShouldBe(120); r.Warnings.ShouldContain(w => w.Code == WarningCodes.PolicyMissing && w.Message == "Outing");
    }
    [Fact] public void E30_The_Deduct_Lunch_Flag_Alone_Decides_Whether_The_Rest_Period_Is_Taken_Off()
    {
        // 弹性班外出跨过午休：扣午休与不扣午休的有效分钟差正好等于外出与休息的重叠分钟
        var withLunch = For(FLR()).OutingPolicy(new DurationPolicy(0, 1, RoundingMode.Up, true)).Outing("11:00", "14:00").Punches("08:00", "18:30").Run();
        var withoutLunch = For(FLR()).OutingPolicy(new DurationPolicy(0, 1, RoundingMode.Up, false)).Outing("11:00", "14:00").Punches("08:00", "18:30").Run();
        (withoutLunch.AppliedRequests.Single().EffectiveMinutes - withLunch.AppliedRequests.Single().EffectiveMinutes).ShouldBe(90);

        // 单段固定班把休息配在段中间：同样只看扣午休标志，与班次是否弹性无关
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "FX1R", "FX1R", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(17, 30, 0)) }, 0, 0, TimeSpan.FromHours(12), new TimeSpan(13, 30, 0));
        For(shift).OutingPolicy(new DurationPolicy(0, 1, RoundingMode.Up, false)).Outing("11:00", "14:00").Punches("08:00", "17:30").Run().AppliedRequests.Single().EffectiveMinutes.ShouldBe(180);
        For(shift).OutingPolicy(new DurationPolicy(0, 1, RoundingMode.Up, true)).Outing("11:00", "14:00").Punches("08:00", "17:30").Run().AppliedRequests.Single().EffectiveMinutes.ShouldBe(90);
    }

    [Fact] public void E26_Night_Shift_Morning_Half_Leave_Covers_First_Segment_Only()
    {
        var r = For(NIGHT()).LeaveHalfDay(DayPart.Morning).Punches("1.03:59", "1.08:02").Run();
        r.Segments[0].Flags.ShouldBe(AttendanceIssueFlags.None); r.Segments[0].WorkMinutes.ShouldBe(0); r.Segments[1].Flags.ShouldBe(AttendanceIssueFlags.None); r.AppliedRequests.Single().RawMinutes.ShouldBe(360);
    }
    [Fact] public void E27_Overlapping_Outings_Or_Trips_Count_Their_Union_Once_And_Warn()
    {
        var outings = For(FX4()).Outing("10:00", "12:00").Outing("11:00", "13:00").Run();
        outings.Figures.OutingMinutes.ShouldBe(For(FX4()).Outing("10:00", "13:00").Run().Figures.OutingMinutes);
        outings.Warnings.ShouldContain(w => w.Code == WarningCodes.RequestOverlap);

        var trips = For(FX4()).TripWholeDay().TripWholeDay().Run();
        trips.Figures.BusinessTripMinutes.ShouldBe(For(FX4()).TripWholeDay().Run().Figures.BusinessTripMinutes);
        trips.Warnings.ShouldContain(w => w.Code == WarningCodes.RequestOverlap);
    }

    [Theory]
    [InlineData(DayKind.RestDay, 2)]
    [InlineData(DayKind.PublicHoliday, 1)]
    public void G1_Non_Working_Days_Have_No_Segments_And_No_Issues(DayKind kind, int punches)
    {
        var r = For(FX4()).AsKind(kind).Punches(new[] { "09:00", "12:00" }[..punches]).Run();
        r.Segments.ShouldBeEmpty(); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); r.Figures.PunchCount.ShouldBe(punches); r.Figures.TotalWorkMinutes.ShouldBe(0);
    }

    [Fact] public void G3_Workday_Without_Shift_Warns() { var r = For(FX4()).NoShift().Punches("09:00").Run(); r.Warnings.ShouldContain(w => w.Code == WarningCodes.NoShift); r.Segments.ShouldBeEmpty(); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); }
    [Fact] public void G4_Idempotent()
    {
        var s = For(FX4()).Leave("10:00", "11:00").Outing("14:00", "15:00").Punches("08:03", "11:50", "13:20", "17:00");
        Json(AttendanceCalculator.Calculate(s.Build())).ShouldBe(Json(AttendanceCalculator.Calculate(s.Build())));
    }
    [Fact] public void G6_Order_Independent()
    {
        var s = For(FX4()).Leave("08:00", "09:00").Leave("16:30", "17:30").Outing("10:00", "10:30").Punches("17:30", "13:20", "11:50", "09:00", "08:30");
        Json(AttendanceCalculator.Calculate(s.Build(shuffle: true))).ShouldBe(Json(AttendanceCalculator.Calculate(s.Build())));
    }
    [Fact] public void G7_Segment_Results_Are_Complete()
    {
        For(FX3()).Run().Segments.Select(x => (x.PlannedStartUtc, x.PlannedEndUtc)).ShouldBe(new[] { (Utc("08:00"), Utc("12:00")), (Utc("13:00"), Utc("15:00")), (Utc("15:30"), Utc("17:30")) });
        For(FL()).Run().Segments.Count.ShouldBe(1); For(FL4()).Run().Segments.Count.ShouldBe(2);
        For(NIGHT()).Run().Segments[1].PlannedEndUtc.ShouldBe(Utc("1.08:00"));
    }
}

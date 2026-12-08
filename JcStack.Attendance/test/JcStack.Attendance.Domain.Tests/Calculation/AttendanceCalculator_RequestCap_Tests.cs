using System;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>外出、出差一天最多按当天班次工时计，超出的部分走加班申请，不在这里多记。</summary>
public class AttendanceCalculator_RequestCap_Tests
{
    private static readonly DurationPolicy KeepLunch = new(0, 30, RoundingMode.Up, false);

    private static Shift FixedWithRest() => Shift.CreateFixed(Guid.NewGuid(), null, "FXR", "FXR", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17.5)) }, 0, 0)
        .SetLunch(TimeSpan.FromHours(12), TimeSpan.FromHours(13.5));

    public static TheoryData<string, Func<DayFigures>, int> Requests => new()
    {
        { "fixed-whole-day-outing", () => For(FixedWithRest()).OutingPolicy(KeepLunch).Outing("08:00", "18:30").Run().Figures, 480 },
        { "fixed-whole-day-trip", () => For(FixedWithRest()).TripPolicy(KeepLunch).TripWholeDay().Run().Figures, 480 },
        { "free-whole-day-trip", () => For(FREE()).TripWholeDay().Run().Figures, 480 },
        // 自由打卡班没有时段，按自然日切半天会切出 12 小时；半天就是半个标准工作日
        { "free-half-day-trip", () => For(FREE()).Trip(Request.DayPart.Afternoon).Punches("08:25").Run().Figures, 240 },
        { "free-half-day-leave", () => For(FREE()).LeaveHalfDay(Request.DayPart.Morning).Punches("13:00", "18:00").Run().Figures, 240 },
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public void A_Request_Counts_At_Most_The_Shift_Or_Standard_Workday(string _, Func<DayFigures> figures, int minutes)
    {
        var f = figures();
        (f.OutingMinutes + f.BusinessTripMinutes + f.LeaveMinutes).ShouldBe(minutes);
    }

}

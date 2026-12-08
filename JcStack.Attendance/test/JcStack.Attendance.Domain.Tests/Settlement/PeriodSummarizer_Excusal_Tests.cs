using System;
using Shouldly;
using JcStack.Attendance.Calculation;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Settlement;

public class PeriodSummarizer_Excusal_Tests
{
    private static SummaryFigures Summarize(DayResult day) => new SummaryScenario().Workday(new DateOnly(2026, 8, 3), day).Run().Figures;

    [Theory]
    [InlineData("08:20,17:30", AttendanceIssueFlags.Late)]
    [InlineData("08:00,17:10", AttendanceIssueFlags.EarlyLeave)]
    [InlineData("17:30", AttendanceIssueFlags.MissingCheckIn)]
    [InlineData("08:00", AttendanceIssueFlags.MissingCheckOut)]
    public void Excused_Issue_Is_Not_Counted_In_The_Monthly_Summary(string punches, AttendanceIssueFlags issue)
    {
        var times = punches.Split(',');
        CountOf(Summarize(For(FX2()).Punches(times).Run()), issue).ShouldBe((1, MinutesOf(issue)));

        CountOf(Summarize(For(FX2()).Punches(times).Excuse(issue).Run()), issue).ShouldBe((0, 0));
    }

    private static int MinutesOf(AttendanceIssueFlags issue) => issue switch
    {
        AttendanceIssueFlags.Late => 20,
        AttendanceIssueFlags.EarlyLeave => 20,
        _ => 0,
    };

    private static (int Count, int Minutes) CountOf(SummaryFigures r, AttendanceIssueFlags issue) => issue switch
    {
        AttendanceIssueFlags.Late => (r.LateCount, r.LateMinutes),
        AttendanceIssueFlags.EarlyLeave => (r.EarlyLeaveCount, r.EarlyLeaveMinutes),
        AttendanceIssueFlags.MissingCheckIn => (r.MissingCheckInCount, 0),
        AttendanceIssueFlags.MissingCheckOut => (r.MissingCheckOutCount, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(issue)),
    };

    [Fact]
    public void Excusing_Late_Still_Counts_The_Missing_Check_Out_On_The_Same_Day()
    {
        var r = Summarize(For(FX2()).Punch("08:20").Excuse(AttendanceIssueFlags.Late).Run());

        r.LateCount.ShouldBe(0);
        r.MissingCheckOutCount.ShouldBe(1);
    }

    [Fact]
    public void Excusing_Late_Still_Counts_The_Early_Leave_On_The_Same_Day()
    {
        var r = Summarize(For(FX2()).Punches("08:20", "17:10").Excuse(AttendanceIssueFlags.Late).Run());

        r.LateCount.ShouldBe(0);
        r.EarlyLeaveCount.ShouldBe(1);
        r.EarlyLeaveMinutes.ShouldBe(20);
    }
}

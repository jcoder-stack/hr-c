using System;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;
using static JcStack.Attendance.Settlement.SummaryScenario;

namespace JcStack.Attendance.Settlement;

/// <summary>班次与打卡不符还没处理的天整天不计，只另计待处理天数。</summary>
public class PeriodSummarizer_ShiftMismatch_Tests
{
    private static readonly DateOnly Mismatch = new(2026, 8, 3);
    private static readonly DateOnly Ordinary = new(2026, 8, 4);

    private static CalculationScenario WhiteShiftWithNightPunches()
        => For(FX2()).NightShiftPunches();

    private static SummaryFigures TwoDays(DayResult mismatchDay)
        => new SummaryScenario().Workday(Mismatch, mismatchDay).Workday(Ordinary, Normal()).Run().Figures;

    private static CalculationScenario MismatchWith(string extra) => extra switch
    {
        "none" => WhiteShiftWithNightPunches(),
        "leave" => WhiteShiftWithNightPunches().LeaveHalfDay(DayPart.Morning),
        "outing" => WhiteShiftWithNightPunches().Outing("10:00", "12:00"),
        "trip" => WhiteShiftWithNightPunches().Trip(DayPart.Morning),
        _ => throw new ArgumentOutOfRangeException(nameof(extra)),
    };

    [Theory]
    [InlineData("none")]
    [InlineData("leave")]
    [InlineData("outing")]
    [InlineData("trip")]
    public void Pending_day_counts_nothing_but_pending(string extra)
    {
        // 先确认这天自己确实算出了分钟，汇总里的 0 才是被排除的，而不是本来就没有
        var day = MismatchWith(extra).Run();
        day.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeTrue();
        var own = extra switch
        {
            "leave" => day.Figures.LeaveMinutes,
            "outing" => day.Figures.OutingMinutes,
            "trip" => day.Figures.BusinessTripMinutes,
            _ => day.Figures.TotalWorkMinutes,
        };
        own.ShouldBeGreaterThan(0);

        var result = new SummaryScenario().Workday(Mismatch, day).Workday(Ordinary, Normal()).Run();
        var r = result.Figures;

        r.CalculatedDays.ShouldBe(2);
        r.ShiftMismatchPendingDays.ShouldBe(1);
        r.ActualWorkDays.ShouldBe(1m);
        r.TotalWorkMinutes.ShouldBe(480);
        r.LeaveDays.ShouldBe(0m);
        r.LeaveMinutes.ShouldBe(0);
        result.LeaveByType.ShouldBeEmpty();
        r.OutingDays.ShouldBe(0m);
        r.BusinessTripDays.ShouldBe(0m);
        r.LateCount.ShouldBe(0);
        r.IssueDays.ShouldBe(1);
    }

    [Fact]
    public void Excused_mismatch_is_counted_as_an_ordinary_day()
    {
        var excused = WhiteShiftWithNightPunches().Excuse(AttendanceIssueFlags.ShiftMismatch).Run();
        var r = TwoDays(excused);

        r.ShiftMismatchPendingDays.ShouldBe(0);
        r.ActualWorkDays.ShouldBe(2m);
        r.TotalWorkMinutes.ShouldBe(excused.Figures.TotalWorkMinutes + 480);
    }

    [Fact]
    public void Taking_the_clerk_sheet_settles_a_pending_mismatch_day()
    {
        // 一线人员对账里以文员为准：班次不符一并清掉，这天按文员的 8 小时计入，不再待处理
        var input = WhiteShiftWithNightPunches().Build();
        var taken = AttendanceCalculator.Calculate(input with { ClerkOverride = new ClerkDayOverride(8m, ClerkMarks.None, 0m, Guid.NewGuid()) });
        taken.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();

        var r = TwoDays(taken);
        r.ShiftMismatchPendingDays.ShouldBe(0);
        r.ActualWorkDays.ShouldBe(2m);
        r.TotalWorkMinutes.ShouldBe(960);
    }

    [Fact]
    public void Confirmed_schedule_is_counted_with_its_penalties()
    {
        var r = TwoDays(WhiteShiftWithNightPunches().ScheduleConfirmed().Run());

        r.ShiftMismatchPendingDays.ShouldBe(0);
        r.LateCount.ShouldBe(1);
    }

    [Fact]
    public void Hire_day_is_never_pending()
        => TwoDays(WhiteShiftWithNightPunches().HireDay().Run()).ShiftMismatchPendingDays.ShouldBe(0);

    [Fact]
    public void Pending_never_comes_from_rest_or_presumed_days()
    {
        var r = new SummaryScenario().RestDay(Mismatch, WhiteShiftWithNightPunches().Run()).Workday(Ordinary, Presumed(Normal())).Run().Figures;

        r.ShiftMismatchPendingDays.ShouldBe(0);
    }

    [Fact]
    public void Calculated_days_split_into_actual_absent_leave_and_pending()
    {
        var start = new DateOnly(2026, 8, 3);
        var r = new SummaryScenario()
            .Workday(start, Normal())
            .Workday(start.AddDays(1), Result(new Seg(0, Absent: 480)))
            .Workday(start.AddDays(2), WithRequests(Normal(0), Leave(LeaveType.Personal, 480)))
            .Workday(start.AddDays(3), WhiteShiftWithNightPunches().Run())
            .Workday(start.AddDays(4), WhiteShiftWithNightPunches().Run())
            .Run().Figures;

        r.CalculatedDays.ShouldBe(5);
        r.ActualWorkDays.ShouldBe(1m);
        r.AbsentDays.ShouldBe(1m);
        r.LeaveDays.ShouldBe(1m);
        r.ShiftMismatchPendingDays.ShouldBe(2);
        (r.ActualWorkDays + r.AbsentDays + r.LeaveDays + r.ShiftMismatchPendingDays).ShouldBe(r.CalculatedDays);
    }
}

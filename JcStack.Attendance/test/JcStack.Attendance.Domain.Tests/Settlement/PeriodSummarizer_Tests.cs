using System;
using System.Linq;
using System.Text.Json;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Settlement.SummaryScenario;

namespace JcStack.Attendance.Settlement;

public class PeriodSummarizer_Tests
{
    private static readonly DateOnly D1 = new(2026, 1, 1);

    [Fact] public void Makeup_Count_Sums_Days()
    {
        var r = new SummaryScenario().Makeups(D1, 2).Makeups(D1.AddDays(3), 1).Workdays(22, D1).Run();
        r.Figures.MakeupCount.ShouldBe(3);
    }

    [Fact] public void S1_All_Normal()
    {
        var r = new SummaryScenario().Workdays(22, D1).Run();
        r.Figures.ScheduledDays.ShouldBe(22); r.Figures.CalculatedDays.ShouldBe(22); r.Figures.ActualWorkDays.ShouldBe(22.00m); r.Figures.IssueDays.ShouldBe(0); r.Figures.TotalWorkMinutes.ShouldBe(480 * 22); r.LeaveByType.ShouldBeEmpty();
    }
    [Fact] public void S2_Absence_Minutes_To_Days()
    {
        var r = new SummaryScenario().Workdays(22, D1, d => d == D1 ? Result(new Seg(420, Absent: 60)) : null).Run();
        r.Figures.AbsentMinutes.ShouldBe(60); r.Figures.AbsentDays.ShouldBe(0.13m); r.Figures.ActualWorkDays.ShouldBe(21.87m); r.Figures.IssueDays.ShouldBe(1);
    }
    [Fact] public void S3_Leave_By_Type_Merges_Same_Type()
    {
        var day = WithRequests(Normal(180), Leave(LeaveType.Personal, 240), Leave(LeaveType.Personal, 60));
        var r = new SummaryScenario().Workdays(22, D1, d => d == D1 ? day : null).Run();
        r.Figures.LeaveMinutes.ShouldBe(300); r.Figures.LeaveDays.ShouldBe(0.63m); r.LeaveByType.Single().LeaveType.ShouldBe(LeaveType.Personal); r.LeaveByType.Single().Minutes.ShouldBe(300); r.LeaveByType.Single().Days.ShouldBe(0.63m);
    }
    [Fact] public void S4_Actual_Days_Clamped_To_Zero()
    {
        var r = new SummaryScenario().Workday(D1, WithRequests(Result(new Seg(0, Absent: 570)), Leave(LeaveType.Sick, 480))).Run();
        r.Figures.ActualWorkDays.ShouldBe(0m);
    }
    [Fact] public void S5_Late_Count_Is_Per_Segment_Issue_Days_Per_Day()
    {
        var r = new SummaryScenario().Workday(D1, WithSegments(new Seg(230, Late: 5), new Seg(250, Late: 10))).Run();
        r.Figures.LateCount.ShouldBe(2); r.Figures.LateMinutes.ShouldBe(15); r.Figures.IssueDays.ShouldBe(1);
    }
    [Fact] public void S6_Missing_Punch_Counts()
    {
        var r = new SummaryScenario().Workday(D1, WithSegments(new Seg(0, MissingIn: true), new Seg(0, MissingOut: true))).Workday(D1.AddDays(1), WithSegments(new Seg(0, MissingOut: true), new Seg(250))).Run();
        r.Figures.MissingCheckInCount.ShouldBe(1); r.Figures.MissingCheckOutCount.ShouldBe(2); r.Figures.IssueDays.ShouldBe(2);
    }
    [Fact] public void S7_Calendar_Days_Leave_On_Rest_Day()
    {
        var rest = DayResult.Empty(0, Array.Empty<WarningOutcome>(), new[] { Leave(LeaveType.Annual, 480) }, 480);
        var r = new SummaryScenario().Workdays(5, D1).RestDay(D1.AddDays(5), rest).Run();
        r.Figures.ScheduledDays.ShouldBe(5); r.Figures.LeaveMinutes.ShouldBe(480); r.Figures.LeaveDays.ShouldBe(1.00m); r.Figures.ActualWorkDays.ShouldBe(4.00m);
    }
    [Fact] public void S8_Uncalculated_Days_Count_Neither_As_Attended_Nor_Absent()
    {
        var r = new SummaryScenario().Workdays(22, D1, d => d.Day <= 3 ? Normal(0) with { Figures = Normal(0).Figures with { TotalWorkMinutes = 0 } } : Normal()).Build();
        var input = r with { Days = r.Days.Where(x => x.Date.Day > 3).ToList() };
        var s = PeriodSummarizer.Summarize(input);
        s.Figures.ScheduledDays.ShouldBe(22); s.Figures.CalculatedDays.ShouldBe(19); s.Figures.TotalWorkMinutes.ShouldBe(480 * 19); s.Figures.ActualWorkDays.ShouldBe(19.00m);
    }
    [Fact] public void S9_Free_Clocking_Day_Counts_As_Scheduled()
    {
        var r = new SummaryScenario().Workday(D1, Normal(617) with { Figures = Normal(617).Figures with { ScheduledMinutes = 480 } }).Run();
        r.Figures.ScheduledDays.ShouldBe(1); r.Figures.TotalWorkMinutes.ShouldBe(617); r.Figures.AbsentMinutes.ShouldBe(0); r.Figures.IssueDays.ShouldBe(0);
    }
    [Fact] public void S10_Outing_And_Trip_Do_Not_Reduce_Actual_Days()
    {
        var r = new SummaryScenario().Workday(D1, WithRequests(Normal(), Outing(120))).Workday(D1.AddDays(1), WithRequests(Normal(), Trip(480))).Run();
        r.Figures.OutingDays.ShouldBe(0.25m); r.Figures.BusinessTripDays.ShouldBe(1.00m); r.Figures.ActualWorkDays.ShouldBe(2.00m);
    }
    [Fact] public void S11_Order_Independent_And_Idempotent()
    {
        var s = new SummaryScenario().Workdays(10, D1, d => d.Day % 3 == 0 ? Result(new Seg(450, Late: 30)) : null).RestDay(D1.AddDays(10));
        JsonSerializer.Serialize(PeriodSummarizer.Summarize(s.Build())).ShouldBe(JsonSerializer.Serialize(PeriodSummarizer.Summarize(s.Build(shuffle: true))));
    }
    [Fact] public void S12_Custom_Standard_Minutes()
    {
        var r = new SummaryScenario().Standard(450).Workday(D1, Result(new Seg(390, Absent: 60))).Run();
        r.Figures.AbsentDays.ShouldBe(0.13m); PeriodSummarizer.ToDays(225, 450).ShouldBe(0.50m);
    }
    [Fact] public void S13_Full_Day_Absence_On_570_Minute_Shift_Is_One_Day()
    {
        var r = new SummaryScenario().Workdays(22, D1, d => d == D1 ? Result(570, new Seg(0, Absent: 570, MissingIn: true, MissingOut: true)) : Result(570, new Seg(570))).Run();
        r.Figures.AbsentDays.ShouldBe(1.00m); r.Figures.ActualWorkDays.ShouldBe(21.00m); r.Figures.AbsentMinutes.ShouldBe(570);
    }
    [Fact] public void S14_Leave_Days_Use_Day_Basis_And_Cap_At_One()
    {
        var r = new SummaryScenario().Workday(D1, WithRequests(Result(570, new Seg(285)), Leave(LeaveType.Personal, 285))).Workday(D1.AddDays(1), WithRequests(Result(480, new Seg(0)), Leave(LeaveType.Sick, 600))).Run();
        r.Figures.LeaveDays.ShouldBe(1.50m); r.LeaveByType.Single(x => x.LeaveType == LeaveType.Personal).Days.ShouldBe(0.50m); r.LeaveByType.Single(x => x.LeaveType == LeaveType.Sick).Days.ShouldBe(1.00m); r.Figures.ActualWorkDays.ShouldBe(0.50m);
    }
    [Fact] public void S15_Same_Day_Same_Type_Leaves_Merge_Before_Capping()
    {
        var r = new SummaryScenario().Workday(D1, WithRequests(Result(new Seg(0)), Leave(LeaveType.Personal, 300), Leave(LeaveType.Personal, 300))).Run();
        r.LeaveByType.Single().Days.ShouldBe(1.00m); r.Figures.LeaveDays.ShouldBe(1.00m);
    }

    [Fact]
    public void Presumed_Present_Days_Do_Not_Deduct_Leave_From_Actual_Work_Days()
    {
        var from = new DateOnly(2026, 8, 3);
        var r = new SummaryScenario()
            .Workdays(5, from, d => SummaryScenario.Presumed(d == from ? SummaryScenario.WithRequests(SummaryScenario.Normal(), SummaryScenario.Leave(LeaveType.Personal, 480)) : SummaryScenario.Normal()))
            .RestDay(from.AddDays(6), SummaryScenario.Presumed(SummaryScenario.WithRequests(DayResult.Empty(0, Array.Empty<WarningOutcome>(), Array.Empty<AppliedRequestOutcome>(), 0), SummaryScenario.Leave(LeaveType.Personal, 480))))
            .Run();
        r.Figures.ScheduledDays.ShouldBe(5);
        r.Figures.LeaveDays.ShouldBe(2m);
        r.Figures.ActualWorkDays.ShouldBe(5m);
        r.LeaveByType.Single().Days.ShouldBe(2m);
    }

    [Fact]
    public void Mixed_Month_Deducts_Only_On_System_Days()
    {
        var from = new DateOnly(2026, 8, 3);
        var leave = SummaryScenario.WithRequests(SummaryScenario.Normal(), SummaryScenario.Leave(LeaveType.Personal, 480));
        var r = new SummaryScenario()
            .Workday(from, leave)                                   // 系统：扣 1 天
            .Workday(from.AddDays(1), SummaryScenario.Result(new SummaryScenario.Seg(0, Absent: 480)))  // 系统：旷工 1 天
            .Workday(from.AddDays(2), SummaryScenario.Presumed(leave))  // 推定：不扣
            .Workday(from.AddDays(3), SummaryScenario.Presumed(SummaryScenario.Normal()))
            .Run();
        r.Figures.LeaveDays.ShouldBe(2m);
        r.Figures.ActualWorkDays.ShouldBe(2m);   // 4 − 旷工 1 − 系统日请假 1
    }

    [Fact] public void Overtime_Sums_All_Days_Except_Pending()
    {
        static DayResult WithOvertime(int minutes, AttendanceIssueFlags extra = AttendanceIssueFlags.None)
        {
            var r = Normal();
            return r with { Figures = r.Figures with { OvertimeMinutes = minutes, IssueFlags = r.Figures.IssueFlags | extra } };
        }
        var r = new SummaryScenario()
            .Workday(D1, WithOvertime(120))
            .RestDay(D1.AddDays(1), WithOvertime(480))
            .Workday(D1.AddDays(2), WithOvertime(60, AttendanceIssueFlags.ShiftMismatch))
            .Run();
        r.Figures.OvertimeMinutes.ShouldBe(600);
    }
}

using System;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Settlement.SummaryScenario;

namespace JcStack.Attendance.Settlement;

/// <summary>一线计件/计时表要「周一至五」与「周一至六」两套数：周一至五的应出勤、实际出勤、总出勤与整月数字同一套算法，只数周一至五的日子。</summary>
public class PeriodSummarizer_Weekday_Tests
{
    private static readonly DateOnly Oct1 = new(2026, 10, 1);

    /// <summary>2026 年 10 月：周一至六上班、周日休息，10/1–10/3 法定假；法定假与年假算出勤。</summary>
    private static SummaryScenario October(Func<DateOnly, DayResult?>? result = null, Func<DateOnly, bool>? skip = null)
    {
        var s = new SummaryScenario().Credit(true, LeaveType.Annual).PublicHolidays(3, Oct1);
        for (var d = Oct1.AddDays(3); d.Month == 10; d = d.AddDays(1))
        {
            if (skip?.Invoke(d) == true) continue;
            if (d.DayOfWeek == DayOfWeek.Sunday) s.RestDay(d);
            else s.Workday(d, result?.Invoke(d) ?? Normal());
        }
        return s;
    }

    [Fact]
    public void Full_attendance_splits_out_monday_to_friday()
    {
        var f = October().Run().Figures;

        f.ScheduledDays.ShouldBe(27); f.WeekdayScheduledDays.ShouldBe(22);
        f.ActualWorkDays.ShouldBe(24m); f.WeekdayActualWorkDays.ShouldBe(20m);
        f.TotalAttendanceDays.ShouldBe(27m); f.WeekdayTotalAttendanceDays.ShouldBe(22m);
    }

    [Fact]
    public void Leave_counts_only_on_its_own_weekday()
    {
        var monday = new DateOnly(2026, 10, 12); var saturday = new DateOnly(2026, 10, 17);
        var f = October(d => d == monday ? WithRequests(Normal(0), Leave(LeaveType.Annual, 480))
            : d == saturday ? WithRequests(Normal(0), Leave(LeaveType.Personal, 480)) : null).Run().Figures;

        f.WeekdayActualWorkDays.ShouldBe(19m);
        f.WeekdayTotalAttendanceDays.ShouldBe(22m, "年假算出勤，周六事假不影响周一至五");
        f.TotalAttendanceDays.ShouldBe(26m);
    }

    [Fact]
    public void Days_outside_employment_fill_weekday_scheduled_days_by_their_own_date()
    {
        var monday = new DateOnly(2026, 10, 5); var saturday = new DateOnly(2026, 10, 10);
        bool Gone(DateOnly d) => d == monday || d == saturday;
        var employed = October(skip: Gone).Run().Figures;

        var f = October(skip: Gone).NotEmployed((monday, DayKind.ScheduledWorkday), (saturday, DayKind.ScheduledWorkday)).Run().Figures;

        f.ScheduledDays.ShouldBe(employed.ScheduledDays + 2);
        f.WeekdayScheduledDays.ShouldBe(employed.WeekdayScheduledDays + 1);
        f.WeekdayTotalAttendanceDays.ShouldBe(employed.WeekdayTotalAttendanceDays);
    }
}

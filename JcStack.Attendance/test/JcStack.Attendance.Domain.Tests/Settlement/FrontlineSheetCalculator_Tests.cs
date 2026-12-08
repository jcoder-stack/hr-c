using System.Collections.Generic;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class FrontlineSheetCalculator_Tests
{
    private static SummaryFigures Figures(int scheduled, int weekdayScheduled, decimal actual, decimal weekdayActual,
        decimal weekdayTotal, int holidays, decimal credited = 0m, int notEmployed = 0)
        => SummaryFigures.Empty with
        {
            ScheduledDays = scheduled, WeekdayScheduledDays = weekdayScheduled, ActualWorkDays = actual,
            WeekdayActualWorkDays = weekdayActual, WeekdayTotalAttendanceDays = weekdayTotal,
            PublicHolidayDays = holidays, CreditedLeaveDays = credited, NotEmployedDays = notEmployed
        };

    private static FrontlineSheetFigures Calc(PayType payType, SummaryFigures figures,
        Dictionary<LeaveType, decimal>? leave = null, int standardMinutes = 480, decimal penaltyDays = 0m)
        => FrontlineSheetCalculator.Calculate(payType, figures, leave ?? new Dictionary<LeaveType, decimal>(), standardMinutes, penaltyDays);

    [Fact] // 普工计时全勤：22 / 27，缺勤 0
    public void GeneralHourly_full_month()
    {
        var f = Calc(PayType.GeneralHourly, Figures(scheduled: 27, weekdayScheduled: 22, actual: 24m, weekdayActual: 20m, weekdayTotal: 22m, holidays: 3));
        f.WeekdayActual.ShouldBe(22m); f.Actual.ShouldBe(27m);
        f.WeekdayAbsence.ShouldBe(0m); f.Absence.ShouldBe(0m);
        f.AttendanceRate.ShouldBe(1m); f.WeekdayCheck.ShouldBe(22m); f.Check.ShouldBe(27m);
        f.NormalHours.ShouldBeNull();
    }

    [Fact] // 计时：实际出勤(一至五) 只算上班的天；缺勤(一至五) 照 HR 公式减整月法定假
    public void Hourly_weekday_actual_is_worked_days_only()
    {
        var f = Calc(PayType.Hourly, Figures(scheduled: 27, weekdayScheduled: 22, actual: 23m, weekdayActual: 19m, weekdayTotal: 21m, holidays: 3), standardMinutes: 480);
        f.WeekdayActual.ShouldBe(19m); f.WeekdayAbsence.ShouldBe(0m);
        f.WeekdayCheck.ShouldBe(22m); f.NormalHours.ShouldBe(176m);
    }

    [Fact] // 计时：司龄假不算出勤，进缺勤，出勤率里另加
    public void Hourly_annual_leave_is_absence_but_counts_in_rate()
    {
        var f = Calc(PayType.Hourly, Figures(scheduled: 27, weekdayScheduled: 22, actual: 21m, weekdayActual: 17m, weekdayTotal: 19m, holidays: 3),
            leave: new() { [LeaveType.Annual] = 3m });
        f.Actual.ShouldBe(24m); f.Absence.ShouldBe(3m); f.Check.ShouldBe(27m);
        f.AttendanceRate.ShouldBe(1m);
    }

    [Fact] // 计件：实际出勤不含法定假与司龄假，周一至五的缺勤把法定假算在内
    public void Piece_actual_excludes_holidays_and_annual_leave()
    {
        var f = Calc(PayType.Piece, Figures(scheduled: 27, weekdayScheduled: 22, actual: 21m, weekdayActual: 18m, weekdayTotal: 22m, holidays: 3, credited: 2m),
            leave: new() { [LeaveType.Annual] = 2m, [LeaveType.Personal] = 1m });
        f.WeekdayActual.ShouldBe(18m); f.WeekdayAbsence.ShouldBe(4m);
        f.Actual.ShouldBe(21m); f.Absence.ShouldBe(1m);
        f.AttendanceRate!.Value.ShouldBe(26m / 27m, 0.0001m);
        f.WeekdayCheck.ShouldBeNull(); f.Check.ShouldBeNull();
    }

    [Fact] // 应出勤为 0 时出勤率留空
    public void Rate_is_empty_when_nothing_is_scheduled()
        => Calc(PayType.GeneralHourly, Figures(scheduled: 0, weekdayScheduled: 0, actual: 0m, weekdayActual: 0m, weekdayTotal: 0m, holidays: 0)).AttendanceRate.ShouldBeNull();

    [Fact] // 有不在职的天时，验证列改用总出勤 + 月缺勤
    public void Check_uses_total_plus_absence_when_not_employed_days_exist()
        => Calc(PayType.GeneralHourly, Figures(scheduled: 27, weekdayScheduled: 22, actual: 10m, weekdayActual: 8m, weekdayTotal: 8m, holidays: 0, notEmployed: 17)).Check.ShouldBe(27m);

    [Fact] // 迟到早退折的天数只动周一至六：事假加、实际出勤(周一至六) 减、月缺勤(周一至六) 加，周一至五的各列不动
    public void Late_early_conversion_only_moves_the_monday_to_saturday_columns()
    {
        var f = Calc(PayType.GeneralHourly, Figures(scheduled: 27, weekdayScheduled: 22, actual: 24m, weekdayActual: 20m, weekdayTotal: 22m, holidays: 3), penaltyDays: 0.5m);
        f.PenaltyDays.ShouldBe(0.5m);
        f.WeekdayActual.ShouldBe(22m); f.WeekdayAbsence.ShouldBe(0m); f.WeekdayCheck.ShouldBe(22m);
        f.Actual.ShouldBe(26.5m); f.Absence.ShouldBe(0.5m); f.Check.ShouldBe(27m);
        f.AttendanceRate!.Value.ShouldBe(26.5m / 27m, 0.0001m);
        FrontlineSheetCalculator.FullAttendance(f.Actual, f.WeekdayScheduled).ShouldBe(true);
    }

    [Fact] // 与 HR 十月表里被折算的那一行同构：周一至五缺勤 1 不因折算变动，周一至六缺勤 2 加 0.5
    public void Late_early_conversion_matches_the_hr_sheet_row()
    {
        var f = Calc(PayType.GeneralHourly, Figures(scheduled: 27, weekdayScheduled: 22, actual: 22m, weekdayActual: 19m, weekdayTotal: 21m, holidays: 3),
            leave: new() { [LeaveType.Personal] = 2m }, penaltyDays: 0.5m);
        f.WeekdayActual.ShouldBe(21m); f.WeekdayAbsence.ShouldBe(1m);
        f.Actual.ShouldBe(24.5m); f.Absence.ShouldBe(2.5m);
        f.Check.ShouldBe(27m);
    }

    [Fact] // 计时：正常出勤工时按没折过的实际出勤(周一至五) 算，实际出勤(周一至六) 减
    public void Late_early_conversion_leaves_hourly_normal_hours_unchanged()
    {
        var figures = Figures(scheduled: 27, weekdayScheduled: 22, actual: 23m, weekdayActual: 19m, weekdayTotal: 21m, holidays: 3);
        var before = Calc(PayType.Hourly, figures);
        var f = Calc(PayType.Hourly, figures, penaltyDays: 1m);
        f.WeekdayActual.ShouldBe(19m); f.NormalHours.ShouldBe(176m);
        f.Actual.ShouldBe(before.Actual - 1m);
    }

    [Fact] // 折的天数以本表的实际出勤(周一至六) 为限
    public void Late_early_conversion_is_capped_by_actual()
    {
        var f = Calc(PayType.Piece, Figures(scheduled: 27, weekdayScheduled: 22, actual: 0.3m, weekdayActual: 0.3m, weekdayTotal: 0.3m, holidays: 0), penaltyDays: 0.5m);
        f.PenaltyDays.ShouldBe(0.3m);
        f.Actual.ShouldBe(0m); f.WeekdayActual.ShouldBe(0.3m);
    }

    [Theory]
    [InlineData(22, 22, true)]
    [InlineData(21.99, 22, false)]
    [InlineData(27, 22, true)]   // 周六出勤也算进实际出勤，可以超过周一至五的应出勤
    [InlineData(5, 0, null)]     // 应出勤(周一至周五) 为 0 没有可比的
    public void Full_attendance_compares_actual_monday_to_saturday_with_the_weekday_quota(double actual, int weekdayScheduled, bool? expected)
        => FrontlineSheetCalculator.FullAttendance((decimal)actual, weekdayScheduled).ShouldBe(expected);
}

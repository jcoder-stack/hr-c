using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class FrontlineSheetFormulas_Tests
{
    // 10 月普工计时：应出勤 22 / 27，事假 5（周一至五 3 天），法定 3
    private static PeriodExporter.GeneralHourlyReportRow GeneralHourly(decimal absence) => new()
    {
        WeekdayScheduledDays = 22, WeekdayActualDays = 19, ScheduledDays = 27, ActualDays = 27 - absence, AttendanceRate = (27 - absence) / 27m,
        WeekdayAbsenceDays = 3, AbsenceDays = absence, PersonalDays = 5, PublicHolidayDays = 3, WeekdayCheck = 22, Check = 27, FullAttendance = absence <= 5 ? "是" : "否"
    };

    [Fact]
    public void General_hourly_columns_follow_the_HR_sheet_formulas()
    {
        var formulas = FrontlineSheetFormulas.For(GeneralHourly(absence: 5), excelRow: 6, standardWorkdayMinutes: 480);

        formulas.ShouldBe(new System.Collections.Generic.Dictionary<string, string>
        {
            ["Q"] = "R6+W6+X6+Y6", ["N"] = "M6-Q6", ["P"] = "K6-L6", ["O"] = "N6/M6", ["Z"] = "L6+P6", ["AA"] = "N6+Q6",
            ["AG"] = "IF(N6>=K6,\"是\",\"否\")"
        }, ignoreOrder: true);
    }

    // 10-08 入职，6 天不在职算在月缺勤里，事假 + 旷工 + 丧假 + 病假 只有 5：这一格照写数值，引用它的实际出勤仍可用公式
    [Fact]
    public void Absence_that_the_HR_formula_cannot_reproduce_stays_a_value()
    {
        var formulas = FrontlineSheetFormulas.For(GeneralHourly(absence: 11), excelRow: 4, standardWorkdayMinutes: 480);

        formulas.ShouldNotContainKey("Q");
        formulas["N"].ShouldBe("M4-Q4");
    }

    [Fact]
    public void Hourly_sheet_counts_seniority_leave_as_absence_and_adds_it_back_to_the_rate()
    {
        var row = new PeriodExporter.HourlyReportRow
        {
            WeekdayScheduledDays = 22, WeekdayActualDays = 18, ScheduledDays = 27, ActualDays = 23, AttendanceRate = 24 / 27m,
            WeekdayAbsenceDays = 1, AbsenceDays = 4, PersonalDays = 3, AnnualDays = 1, PublicHolidayDays = 3, WeekdayCheck = 22, Check = 27, NormalHours = 168
        };

        var formulas = FrontlineSheetFormulas.For(row, excelRow: 5, standardWorkdayMinutes: 480);

        (formulas["Q"], formulas["O"], formulas["P"], formulas["AC"]).ShouldBe(("R5+S5+V5+W5+X5", "(N5+S5)/M5", "K5-L5-T5", "(T5+L5)*8"));
    }

    // 计件的实际出勤(周一至周六) 只算上班，是数值；出勤率把法定假、司龄假加回去
    [Fact]
    public void Piece_sheet_keeps_actual_attendance_as_a_value()
    {
        var row = new PeriodExporter.PieceReportRow
        {
            WeekdayScheduledDays = 22, WeekdayActualDays = 18, ScheduledDays = 27, ActualDays = 21, AttendanceRate = 24 / 27m,
            WeekdayAbsenceDays = 4, AbsenceDays = 3, PersonalDays = 3, PublicHolidayDays = 3
        };

        var formulas = FrontlineSheetFormulas.For(row, excelRow: 44, standardWorkdayMinutes: 480);

        formulas.ShouldNotContainKey("O");
        (formulas["P"], formulas["Q"], formulas["AG"]).ShouldBe(("ROUND(L44-M44,2)", "V44+R44+W44+X44", "(O44+T44+S44)/N44"));
    }

    [Fact]
    public void Manual_settlement_rows_get_no_formulas()
        => FrontlineSheetFormulas.For(new PeriodExporter.PieceReportRow(), excelRow: 4, standardWorkdayMinutes: 480).ShouldBeEmpty();
}

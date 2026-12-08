using System;
using System.Collections.Generic;
using System.Globalization;

namespace JcStack.Attendance.Settlement;

/// <summary>一线三张表（普工计时、计时、计件）里 HR 表本来就是公式的列，导出时照 HR 的公式写成 Excel 公式，HR 改了某格，相关列跟着变。
/// 列字母对应模板 <c>hr-general-hourly-report.xlsx</c>、<c>hr-hourly-report.xlsx</c>、<c>hr-piece-report.xlsx</c>。
/// 只有公式算出来与系统的数一致时才写公式，否则写数值：入离职月不在职的天、调班差异、调休算出勤、没有单独成列的假，
/// 都不在 HR 公式引用的列里，照公式算会多算出勤（HR 对这类人也是手改的）。人工核算的人数字列留空，不写公式。</summary>
internal static class FrontlineSheetFormulas
{
    private const decimal Tolerance = 0.005m;

    /// <param name="excelRow">这一行在工作表里的行号，从 1 起。</param>
    /// <param name="standardWorkdayMinutes">计时表「正常出勤工时(H)」按标准工作日小时数折。</param>
    /// <returns>列字母 → 公式（不带等号）。</returns>
    public static IReadOnlyDictionary<string, string> For(PeriodExporter.FrontlineReportRow row, int excelRow, int standardWorkdayMinutes)
    {
        var formulas = new Dictionary<string, string>();
        void Add(string column, decimal? actual, decimal expected, string formula)
        {
            if (actual is { } value && Math.Abs(value - expected) < Tolerance) formulas[column] = formula;
        }
        void AddFull(string column, string actualColumn, string quotaColumn, decimal actual, int quota)
        {
            if (row.FullAttendance is { } full && full == (actual >= quota ? "是" : "否"))
                formulas[column] = $"IF({actualColumn}{excelRow}>={quotaColumn}{excelRow},\"是\",\"否\")";
        }
        string R(string column) => column + excelRow;
        static decimal V(decimal? value) => value ?? 0m;

        decimal weekdayScheduled = row.WeekdayScheduledDays ?? 0, scheduled = row.ScheduledDays ?? 0;
        var weekdayActual = V(row.WeekdayActualDays); var actual = V(row.ActualDays); var absence = V(row.AbsenceDays); var weekdayAbsence = V(row.WeekdayAbsenceDays);
        var personal = V(row.PersonalDays); var annual = V(row.AnnualDays); decimal holidays = row.PublicHolidayDays ?? 0;
        var absent = V(row.AbsentDays); var bereavement = V(row.BereavementDays); var sick = V(row.SickDays);
        if (row.WeekdayScheduledDays == null || row.ScheduledDays == null) return formulas;

        switch (row)
        {
            // K 应5 · L 实5 · M 应6 · N 实6 · O 出勤率 · P 缺5 · Q 缺6 · R 事假 · S 司龄 · T 法定 · W 旷工 · X 丧假 · Y 病假 · Z/AA 验证列 · AG 全勤
            case PeriodExporter.GeneralHourlyReportRow g:
                Add("Q", row.AbsenceDays, personal + absent + bereavement + sick, $"{R("R")}+{R("W")}+{R("X")}+{R("Y")}");
                Add("N", row.ActualDays, scheduled - absence, $"{R("M")}-{R("Q")}");
                Add("P", row.WeekdayAbsenceDays, weekdayScheduled - weekdayActual, $"{R("K")}-{R("L")}");
                if (scheduled != 0) Add("O", row.AttendanceRate, actual / scheduled, $"{R("N")}/{R("M")}");
                Add("Z", g.WeekdayCheck, weekdayActual + weekdayAbsence, $"{R("L")}+{R("P")}");
                Add("AA", g.Check, actual + absence, $"{R("N")}+{R("Q")}");
                AddFull("AG", "N", "K", actual, (int)weekdayScheduled);
                break;
            // K 应5 · L 实5 · M 应6 · N 实6 · O 出勤率 · P 缺5 · Q 缺6 · R 事假 · S 司龄 · T 法定 · V 旷工 · W 丧假 · X 病假 · Y/Z 验证列 · AC 正常出勤工时 · AE 全勤
            case PeriodExporter.HourlyReportRow h:
                Add("Q", row.AbsenceDays, personal + annual + absent + bereavement + sick, $"{R("R")}+{R("S")}+{R("V")}+{R("W")}+{R("X")}");
                Add("N", row.ActualDays, scheduled - absence, $"{R("M")}-{R("Q")}");
                Add("P", row.WeekdayAbsenceDays, weekdayScheduled - weekdayActual - holidays, $"{R("K")}-{R("L")}-{R("T")}");
                if (scheduled != 0) Add("O", row.AttendanceRate, (actual + annual) / scheduled, $"({R("N")}+{R("S")})/{R("M")}");
                Add("Y", h.WeekdayCheck, weekdayActual + weekdayAbsence + holidays, $"{R("L")}+{R("P")}+{R("T")}");
                Add("Z", h.Check, actual + absence, $"{R("N")}+{R("Q")}");
                var hours = standardWorkdayMinutes / 60m;
                Add("AC", h.NormalHours, (holidays + weekdayActual) * hours, $"({R("T")}+{R("L")})*{hours.ToString(CultureInfo.InvariantCulture)}");
                AddFull("AE", "N", "K", actual, (int)weekdayScheduled);
                break;
            // L 应5 · M 实5 · N 应6 · O 实6 · P 缺5 · Q 缺6 · R 事假 · S 司龄 · T 法定 · V 旷工 · W 丧假 · X 病假 · AG 出勤率 · AH 全勤；实际出勤(一至六) 只算上班，照写数值
            case PeriodExporter.PieceReportRow:
                Add("Q", row.AbsenceDays, absent + personal + bereavement + sick, $"{R("V")}+{R("R")}+{R("W")}+{R("X")}");
                Add("P", row.WeekdayAbsenceDays, Math.Round(weekdayScheduled - weekdayActual, 2, MidpointRounding.AwayFromZero), $"ROUND({R("L")}-{R("M")},2)");
                if (scheduled != 0) Add("AG", row.AttendanceRate, (actual + holidays + annual) / scheduled, $"({R("O")}+{R("T")}+{R("S")})/{R("N")}");
                AddFull("AH", "O", "L", actual, (int)weekdayScheduled);
                break;
        }
        return formulas;
    }
}

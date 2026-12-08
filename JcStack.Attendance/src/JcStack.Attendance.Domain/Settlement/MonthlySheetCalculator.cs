namespace JcStack.Attendance.Settlement;

/// <summary>「月薪考勤统计」里由汇总数字换算出来的出勤列；迟到早退累计折掉的天数从实际出勤、总出勤里减去，加到月缺勤里。</summary>
public sealed record MonthlySheetFigures(int Scheduled, decimal Actual, decimal Total, decimal Absence, decimal PenaltyDays);

public static class MonthlySheetCalculator
{
    /// <param name="penalty">迟到早退累计折事假规则；为空即没有这条规则。折的天数以实际出勤为限。</param>
    public static MonthlySheetFigures Calculate(SummaryFigures figures, LateEarlyPenalty? penalty)
    {
        var penaltyDays = penalty?.DaysFor(figures.LateMinutes, figures.EarlyLeaveMinutes, figures.ActualWorkDays) ?? 0m;
        return new MonthlySheetFigures(figures.ScheduledDays, figures.ActualWorkDays - penaltyDays,
            figures.TotalAttendanceDays - penaltyDays, figures.AbsenceDays + penaltyDays, penaltyDays);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Settlement;

/// <summary>一线三张表（普工计时、计时、计件）里由汇总数字换算出来的列；不取整、不截断，计时表的周一至五缺勤照 HR 公式可能为负。</summary>
public sealed record FrontlineSheetFigures(
    int WeekdayScheduled, decimal WeekdayActual, int Scheduled, decimal Actual,
    decimal? AttendanceRate, decimal WeekdayAbsence, decimal Absence,
    decimal? WeekdayCheck, decimal? Check, decimal? NormalHours, decimal PenaltyDays = 0m, decimal RateNumerator = 0m)
{
    /// <summary>出勤率的分母，即应出勤天数(周一至周六)；部门出勤率按分子之和 ÷ 分母之和合。</summary>
    public int RateDenominator => Scheduled;
}

public static class FrontlineSheetCalculator
{
    private static readonly LeaveType[] GeneralHourlyCheckLeaveTypes =
        { LeaveType.Personal, LeaveType.Bereavement, LeaveType.Sick };

    /// <summary>payType 只接受 GeneralHourly、Hourly、Piece；月薪走月薪表。</summary>
    /// <param name="penaltyDays">迟到早退累计折掉的天数：只从实际出勤(周一至六) 里减去，加到月缺勤(周一至六) 与验证列的事假里，周一至五的各列不动；
    /// 以本表的实际出勤(周一至六) 封顶，实际折掉的天数见 <see cref="FrontlineSheetFigures.PenaltyDays"/>。</param>
    public static FrontlineSheetFigures Calculate(PayType payType, SummaryFigures figures,
        IReadOnlyDictionary<LeaveType, decimal> leaveDays, int standardWorkdayMinutes, decimal penaltyDays = 0m)
    {
        if (payType is not (PayType.GeneralHourly or PayType.Hourly or PayType.Piece))
            throw new ArgumentOutOfRangeException(nameof(payType), payType, "一线表只支持普工计时、计时、计件");

        var annual = leaveDays.GetValueOrDefault(LeaveType.Annual, 0m);
        var holidays = figures.PublicHolidayDays;
        var piece = payType == PayType.Piece;
        var hourly = payType == PayType.Hourly;

        var weekdayActual = payType == PayType.GeneralHourly ? figures.WeekdayTotalAttendanceDays : figures.WeekdayActualWorkDays;
        var actualBeforePenalty = piece ? figures.ActualWorkDays : figures.TotalAttendanceDays;
        var penalty = Math.Min(Math.Max(penaltyDays, 0m), Math.Max(actualBeforePenalty, 0m));
        var actual = actualBeforePenalty - penalty;
        var weekdayAbsence = figures.WeekdayScheduledDays - weekdayActual - (hourly ? holidays : 0);
        var absence = figures.AbsenceDays + penalty;

        var rateNumerator = actual + (piece ? holidays : 0) + (piece || hourly ? annual : 0);
        decimal? rate = figures.ScheduledDays == 0 ? null : rateNumerator / figures.ScheduledDays;

        decimal? weekdayCheck = piece ? null : weekdayActual + weekdayAbsence + (hourly ? holidays : 0);
        decimal? check = piece ? null : CheckDays(hourly, figures, actual, absence, leaveDays, penalty);
        decimal? normalHours = hourly ? (holidays + weekdayActual) * standardWorkdayMinutes / 60m : null;

        return new FrontlineSheetFigures(figures.WeekdayScheduledDays, weekdayActual, figures.ScheduledDays, actual,
            rate, weekdayAbsence, absence, weekdayCheck, check, normalHours, penalty, rateNumerator);
    }

    /// <summary>一线表的「全勤」，照 HR 表里的公式：实际出勤天数(周一至周六) 不少于当月应出勤天数(周一至周五) 即全勤；应出勤(周一至周五) 为 0 时没有可比的，返回 null。</summary>
    public static bool? FullAttendance(decimal actual, int weekdayScheduled)
        => weekdayScheduled == 0 ? null : actual >= weekdayScheduled;

    private static decimal CheckDays(bool hourly, SummaryFigures figures, decimal actual, decimal absence,
        IReadOnlyDictionary<LeaveType, decimal> leaveDays, decimal penalty)
        => figures.NotEmployedDays > 0 || figures.ScheduleAdjustmentDays != 0 || figures.PaidRestDays > 0
            ? figures.TotalAttendanceDays - penalty + absence
            : actual + figures.AbsentDays
                + GeneralHourlyCheckLeaveTypes.Sum(type => leaveDays.GetValueOrDefault(type, 0m)) + penalty
                + (hourly ? leaveDays.GetValueOrDefault(LeaveType.Annual, 0m) : 0m);
}

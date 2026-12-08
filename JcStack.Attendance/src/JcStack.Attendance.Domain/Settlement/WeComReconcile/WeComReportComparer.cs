using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Settlement.WeComReconcile;

/// <summary>系统这边一个人的周期数字。</summary>
/// <param name="LateDays">迟到的天数：企微「迟到次数」按天计，一天多段迟到只算 1 次；汇总里的 LateCount 按段，不能直接比。</param>
public sealed record WeComReconcileOurSide(SettlementMode Mode, SummaryFigures Figures, IReadOnlyList<LeaveTypeMinutes> Leaves, int LateDays, int EarlyDays);

/// <param name="Theirs">企微的值；空格按 0。</param>
/// <param name="Ours">系统的值，已按这一列的比对精度取整。</param>
/// <param name="TheirHours">按天计的列（病假等、出差）：企微天数按我们这类记录每天平均时长折出的小时；我们没有这类记录时为空。</param>
public sealed record WeComReconcileCell(
    WeComReportColumn Column, WeComReconcileCellStatus Status, string TheirText,
    decimal? Theirs = null, decimal? Ours = null, decimal? TheirHours = null, decimal? OurHours = null);

public static class WeComReportComparer
{
    /// <summary>逐列比对一个人。<paramref name="precision"/> 是本表每列的比对精度（<see cref="WeComMonthlyReport.PrecisionOf"/>）。</summary>
    public static List<WeComReconcileCell> Compare(WeComReportPerson person, WeComReconcileOurSide ours, IReadOnlyList<WeComReportColumn> columns,
        Func<WeComReportColumn, int> precision)
    {
        var result = new List<WeComReconcileCell>();
        foreach (var column in columns)
        {
            var cell = person.Cells.GetValueOrDefault(column.Key) ?? WeComReportCell.Parse(null);
            if (ours.Mode == SettlementMode.Manual || (ours.Mode == SettlementMode.PresumedPresent && column.PunchBased))
                result.Add(new WeComReconcileCell(column, WeComReconcileCellStatus.NotComparedSettlement, cell.Text));
            else if (!cell.IsNumber)
                result.Add(new WeComReconcileCell(column, WeComReconcileCellStatus.Unreadable, cell.Text));
            else
                result.Add(CompareCell(column, cell, ours, precision(column)));
        }
        return result;
    }

    private static WeComReconcileCell CompareCell(WeComReportColumn column, WeComReportCell cell, WeComReconcileOurSide ours, int decimals)
    {
        var theirs = cell.Value ?? 0m;
        var (raw, dayMinutes) = OurValue(column, ours);
        // 空格是 0，按我们的原值精确比；有数的格子按本列的显示精度取整
        var shown = cell.IsEmpty ? raw : Math.Round(raw, decimals, MidpointRounding.AwayFromZero);
        var status = shown == theirs ? WeComReconcileCellStatus.Agree : WeComReconcileCellStatus.Differ;
        if (!column.DayBased) return new WeComReconcileCell(column, status, cell.Text, theirs, shown);

        // 企微只给天数不给是哪几天：按我们这类记录每天平均的时长折成小时，HR 能看出差在天数还是差在每天的时长
        var ourHours = Math.Round(dayMinutes / 60m, 2);
        decimal? theirHours = raw == 0 ? (theirs == 0 ? 0m : null) : Math.Round(theirs * dayMinutes / 60m / raw, 2);
        return new WeComReconcileCell(column, status, cell.Text, theirs, shown, theirHours, ourHours);
    }

    /// <returns>（系统的值，按天计的列对应的分钟数）</returns>
    private static (decimal Value, int DayMinutes) OurValue(WeComReportColumn column, WeComReconcileOurSide ours)
    {
        var f = ours.Figures;
        if (column.LeaveType is { } type)
        {
            var leaves = ours.Leaves.Where(l => l.LeaveType == type).ToList();
            var minutes = leaves.Sum(l => l.Minutes);
            return (column.DayBased ? leaves.Sum(l => l.Days) : minutes / 60m, minutes);
        }
        return column.Key switch
        {
            // 企微的应出勤不含法定假与调休算出勤的天，只算在职的日子，也照个人实际排班；比之前先把我们多计的这几部分去掉
            WeComReportColumns.ScheduledDays => (f.ScheduledDays - f.PublicHolidayDays - f.NotEmployedDays - f.ScheduleAdjustmentDays - f.PaidRestDays, 0),
            WeComReportColumns.ActualDays => (f.ActualWorkDays, 0),
            WeComReportColumns.WorkHours => (f.TotalWorkMinutes / 60m, 0),
            WeComReportColumns.LateCount => (ours.LateDays, 0),
            WeComReportColumns.LateMinutes => (f.LateMinutes, 0),
            WeComReportColumns.EarlyCount => (ours.EarlyDays, 0),
            WeComReportColumns.EarlyMinutes => (f.EarlyLeaveMinutes, 0),
            WeComReportColumns.AbsentMinutes => (f.AbsentMinutes, 0),
            WeComReportColumns.MissingCount => (f.MissingCheckInCount + f.MissingCheckOutCount, 0),
            WeComReportColumns.MakeupCount => (f.MakeupCount, 0),
            WeComReportColumns.Outing => (f.OutingMinutes / 60m, 0),
            WeComReportColumns.BusinessTrip => (f.BusinessTripDays, f.BusinessTripMinutes),
            _ => throw new ArgumentOutOfRangeException(nameof(column), column.Key, null)
        };
    }
}

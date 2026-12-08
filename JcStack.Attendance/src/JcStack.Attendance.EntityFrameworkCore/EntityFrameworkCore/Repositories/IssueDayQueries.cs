using System.Linq;
using JcStack.Attendance.Correction;

namespace JcStack.Attendance.Calculation;

/// <summary>
/// 复核标记的唯一定义：这天落在某条生效中的人工纠正区间内。
/// 按日异常列表、按人聚合、月报的「只看未复核」三处都从这里取，口径不能各写一份。
/// Corrected 是改过数字的纠正（含豁免），Confirmed 是只确认无误的记录；Reviewed 两者任一即为真。
/// 确认排班不单独算复核：它总与一条确认一起写，确认被系统撤销后这天要回到未复核。
/// </summary>
internal static class IssueDayQueries
{
    internal static IQueryable<ReviewedIssueDay> WithReviewed(IQueryable<AttendanceDay> days, IQueryable<AttendanceCorrection> corrections)
        => days.Select(d => new
            {
                Day = d,
                Corrected = corrections.Any(c => c.EmployeeId == d.EmployeeId && c.Status == CorrectionStatus.Active && c.Kind != CorrectionKind.Confirm && c.Kind != CorrectionKind.ConfirmSchedule && c.Kind != CorrectionKind.LeaveDuration && c.Kind != CorrectionKind.KeepSystem && c.DateFrom <= d.Date && c.DateTo >= d.Date),
                Confirmed = corrections.Any(c => c.EmployeeId == d.EmployeeId && c.Status == CorrectionStatus.Active && c.Kind == CorrectionKind.Confirm && c.DateFrom <= d.Date && c.DateTo >= d.Date)
            })
            .Select(x => new ReviewedIssueDay
            {
                Day = x.Day,
                Corrected = x.Corrected,
                Confirmed = x.Confirmed,
                Reviewed = x.Corrected || x.Confirmed
            });

    internal static ReviewKind KindOf(bool corrected, bool confirmed)
        => corrected ? ReviewKind.Corrected : confirmed ? ReviewKind.Confirmed : ReviewKind.None;
}

internal sealed class ReviewedIssueDay
{
    public AttendanceDay Day { get; set; } = null!;
    public bool Reviewed { get; set; }
    public bool Corrected { get; set; }
    public bool Confirmed { get; set; }
}

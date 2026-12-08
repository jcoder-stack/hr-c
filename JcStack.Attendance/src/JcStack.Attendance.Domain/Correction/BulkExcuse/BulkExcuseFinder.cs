using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Settlement;
using Volo.Abp.Domain.ChangeTracking;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Correction.BulkExcuse;

/// <summary>批量豁免旷工要列出的日子的唯一查询入口：只读，载入数据后交 <see cref="AbsentDays"/> 判定。导出、预览与导入都走这里。</summary>
public class BulkExcuseFinder : DomainService
{
    private readonly PeriodManager _periods;
    private readonly IAttendanceDayRepository _days;
    private readonly ICorrectionRepository _corrections;
    private readonly IClosedPeriodGuard _closed;

    public BulkExcuseFinder(PeriodManager periods, IAttendanceDayRepository days, ICorrectionRepository corrections, IClosedPeriodGuard closed)
    {
        _periods = periods; _days = days; _corrections = corrections; _closed = closed;
    }

    /// <summary>周期里截至昨天的旷工日：今天还没过完，下班卡可能只是还没打；今天的只计数，见 <see cref="AbsentDayFinding.Today"/>。</summary>
    [DisableEntityChangeTracking]
    public virtual async Task<AbsentDayFinding> FindAsync(AttendancePeriod period)
    {
        if (period.IsClosed) return AbsentDayFinding.None;
        var today = await _periods.GetTodayAsync();
        var from = period.DateFrom;
        var to = period.DateTo >= today ? today : period.DateTo;
        if (from > to) return AbsentDayFinding.None;

        return AbsentDays.Judge(new AbsentDayInput(await _days.GetAbsentDaysAsync(from, to),
            await _corrections.GetListInRangeAsync(from, to, activeOnly: true),
            await _closed.GetClosedRangesAsync(from, to), today));
    }
}

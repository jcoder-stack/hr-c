using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Volo.Abp.Domain.ChangeTracking;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Correction.BulkMakeup;

/// <summary>批量补卡要列出的日子的唯一查询入口：只读，载入数据后交 <see cref="MissingCards"/> 判定。导出、预览与导入都走这里。</summary>
public class BulkMakeupFinder : DomainService
{
    private readonly PeriodManager _periods;
    private readonly IAttendanceDayRepository _days;
    private readonly ICorrectionRepository _corrections;
    private readonly IClosedPeriodGuard _closed;
    private readonly WeComNoRecordFinder _weComNoRecord;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public BulkMakeupFinder(PeriodManager periods, IAttendanceDayRepository days, ICorrectionRepository corrections, IClosedPeriodGuard closed,
        WeComNoRecordFinder weComNoRecord, ITenantTimeZoneProvider tenantTimeZone)
    {
        _periods = periods; _days = days; _corrections = corrections; _closed = closed; _weComNoRecord = weComNoRecord; _tenantTimeZone = tenantTimeZone;
    }

    /// <summary>周期里截至昨天的缺卡日：今天还没过完，缺的下班卡可能只是还没打。</summary>
    [DisableEntityChangeTracking]
    public virtual async Task<List<MissingCardDay>> FindAsync(AttendancePeriod period)
    {
        if (period.IsClosed) return new List<MissingCardDay>();
        var today = await _periods.GetTodayAsync();
        var from = period.DateFrom;
        var to = period.DateTo >= today ? today.AddDays(-1) : period.DateTo;
        if (from > to) return new List<MissingCardDay>();

        var days = await _days.GetMakeupCandidateDaysAsync(from, to);
        if (days.Count == 0) return new List<MissingCardDay>();
        var weCom = (await _weComNoRecord.FindAsync(period)).PendingDays.Select(d => (d.EmployeeId, d.Date)).ToHashSet();
        return MissingCards.Judge(new MissingCardInput(days,
            await _corrections.GetListInRangeAsync(from, to, activeOnly: true),
            await _closed.GetClosedRangesAsync(from, to),
            weCom,
            await _tenantTimeZone.GetAsync()));
    }
}

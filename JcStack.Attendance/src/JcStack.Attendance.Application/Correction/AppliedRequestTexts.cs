using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction.BulkMakeup;
using JcStack.Attendance.Import;
using JcStack.Attendance.Request;
using JcStack.Attendance.Timing;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Correction;

/// <summary>
/// 每一天核算采用了的已通过请假、外出、出差，写成「事假 09:00–12:00；外出 14:00–16:00」，没有的天不在结果里。
/// 批量豁免旷工表与缺卡待填表共用，HR 对着它判断这天的异常是不是因请假外出出差而起。
/// </summary>
public class AppliedRequestTexts : ITransientDependency
{
    private readonly IAttendanceDayRepository _days;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public AppliedRequestTexts(IAttendanceDayRepository days, ILeaveRequestRepository leaves, IOutingRequestRepository outings,
        IBusinessTripRequestRepository trips, ITenantTimeZoneProvider tenantTimeZone)
    {
        _days = days; _leaves = leaves; _outings = outings; _trips = trips; _tenantTimeZone = tenantTimeZone;
    }

    public virtual async Task<Dictionary<(Guid EmployeeId, DateOnly Date), string>> LoadAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to)
        => employeeIds.Count == 0 ? new() : await DescribeAsync(await _days.GetListByEmployeesAsync(employeeIds, from, to));

    public virtual async Task<Dictionary<(Guid EmployeeId, DateOnly Date), string>> DescribeAsync(IReadOnlyCollection<AttendanceDay> days)
    {
        var result = new Dictionary<(Guid, DateOnly), string>();
        var withRequests = days.Where(d => d.AppliedRequests.Count > 0).ToList();
        if (withRequests.Count == 0) return result;

        var from = withRequests.Min(d => d.Date);
        var to = withRequests.Max(d => d.Date);
        var ids = withRequests.SelectMany(d => d.AppliedRequests).Select(r => r.RequestId).ToHashSet();
        var leaves = (await _leaves.GetListAsync(null, from, to, ImportedRequestStatus.Approved)).Where(r => ids.Contains(r.Id)).ToDictionary(r => r.Id);
        var outings = (await _outings.GetListAsync(null, from, to, ImportedRequestStatus.Approved)).Where(r => ids.Contains(r.Id)).ToDictionary(r => r.Id);
        var trips = (await _trips.GetListAsync(null, from, to, ImportedRequestStatus.Approved)).Where(r => ids.Contains(r.Id)).ToDictionary(r => r.Id);
        var zone = await _tenantTimeZone.GetAsync();

        string Range(DateTime startUtc, DateTime endUtc, DateOnly date)
            => $"{BulkMakeupSheet.TimeText(LocalTime.ToLocal(startUtc, zone), date)}–{BulkMakeupSheet.TimeText(LocalTime.ToLocal(endUtc, zone), date)}";

        foreach (var day in withRequests)
        {
            var parts = new List<string>();
            foreach (var applied in day.AppliedRequests)
            {
                var text = applied.Kind switch
                {
                    AppliedRequestKind.Leave when leaves.GetValueOrDefault(applied.RequestId) is { } l
                        => $"{CorrectionPresenter.DescribeLeaveType(l.LeaveType)} " + (l.StartUtc is { } s && l.EndUtc is { } e
                            ? Range(s, e, day.Date)
                            : Parts(l.DateFrom, l.StartPart, l.DateTo, l.EndPart, day.Date)),
                    AppliedRequestKind.Outing when outings.GetValueOrDefault(applied.RequestId) is { } o => $"外出 {Range(o.StartUtc, o.EndUtc, day.Date)}",
                    AppliedRequestKind.BusinessTrip when trips.GetValueOrDefault(applied.RequestId) is { } t => $"出差 {Parts(t.DateFrom, t.StartPart, t.DateTo, t.EndPart, day.Date)}",
                    _ => null
                };
                if (text != null && !parts.Contains(text)) parts.Add(text);
            }
            if (parts.Count > 0) result[(day.EmployeeId, day.Date)] = string.Join("；", parts);
        }
        return result;
    }

    /// <summary>按上下午记的单：只在这一天就写「上午」「下午」或「全天」，跨天写起止日期与上下午。</summary>
    private static string Parts(DateOnly from, DayPart? startPart, DateOnly to, DayPart? endPart, DateOnly date)
    {
        string Name(DayPart? part) => part == DayPart.Afternoon ? "下午" : "上午";
        if (from == date && to == date)
            return startPart == null && endPart == null ? "全天" : startPart == endPart ? Name(startPart) : "全天";
        return $"{from:MM-dd} {Name(startPart ?? DayPart.Morning)}–{to:MM-dd} {(endPart == null ? "下午" : Name(endPart))}";
    }
}

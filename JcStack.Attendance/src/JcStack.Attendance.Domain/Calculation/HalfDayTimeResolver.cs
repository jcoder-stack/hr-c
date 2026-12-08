using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Calculation;

/// <summary>一张按半天申请的单：请假（半天粒度，带假别）或出差。</summary>
public sealed record HalfDaySpan(Guid RequestId, Guid EmployeeId, RequestKind Kind, LeaveType? LeaveType, DateOnly DateFrom, DateOnly DateTo, DayPart StartPart, DayPart EndPart);

/// <summary>半天单落到具体时刻（UTC）。整单起止按起始日、结束日各自的班次换算，换算不出的一端为空；
/// <see cref="Days"/> 只含能换算出来的那几天。</summary>
public sealed record HalfDayTimes(DateTime? StartUtc, DateTime? EndUtc, IReadOnlyDictionary<DateOnly, UtcInterval> Days);

/// <summary>把半天单的上午 / 下午换算成当天班次上的具体时刻，与核算切半天同一口径，只供展示。</summary>
public class HalfDayTimeResolver : ITransientDependency
{
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IShiftRepository _shifts;
    private readonly IAttendanceDayRepository _days;
    private readonly IRequestPolicyRepository _policies;
    private readonly ISettingProvider _settings;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public HalfDayTimeResolver(IEmployeeDayScheduleRepository schedules, IShiftRepository shifts, IAttendanceDayRepository days,
        IRequestPolicyRepository policies, ISettingProvider settings, ITenantTimeZoneProvider tenantTimeZone)
    {
        _schedules = schedules; _shifts = shifts; _days = days; _policies = policies; _settings = settings; _tenantTimeZone = tenantTimeZone;
    }

    public virtual async Task<Dictionary<Guid, HalfDayTimes>> ResolveAsync(IReadOnlyCollection<HalfDaySpan> spans)
    {
        var result = new Dictionary<Guid, HalfDayTimes>();
        if (spans.Count == 0) return result;

        var employeeIds = spans.Select(s => s.EmployeeId).Distinct().ToList();
        var from = spans.Min(s => s.DateFrom); var to = spans.Max(s => s.DateTo);
        var schedules = (await _schedules.GetListByEmployeesAsync(employeeIds, from, to)).ToDictionary(s => (s.EmployeeId, s.Date));
        var shiftIds = schedules.Values.Where(s => s.ShiftId.HasValue).Select(s => s.ShiftId!.Value).Distinct().ToList();
        var shifts = shiftIds.Count > 0 ? (await _shifts.GetListByIdsAsync(shiftIds)).ToDictionary(s => s.Id) : new Dictionary<Guid, Shift>();
        // 弹性班的半天按当天到岗收窄，到岗取已落库的进卡；只有弹性班的日子才需要日结果
        var flexibleDays = schedules.Values.Where(s => s.ShiftId is { } id && shifts.TryGetValue(id, out var sh) && sh.AsOf(s.Date).Type == ShiftType.Flexible).ToList();
        var checkIns = flexibleDays.Count == 0 ? new Dictionary<(Guid, DateOnly), DateTime?>()
            : (await _days.GetListByEmployeesAsync(flexibleDays.Select(s => s.EmployeeId).Distinct().ToList(), flexibleDays.Min(s => s.Date), flexibleDays.Max(s => s.Date)))
                .ToDictionary(d => (d.EmployeeId, d.Date), d => d.Segments.OrderBy(x => x.Index).FirstOrDefault()?.CheckInUtc);
        var split = TimeSpan.Parse((await _settings.GetOrNullAsync(AttendanceSettings.CalcHalfDaySplitTime))!);
        var byWorkMinutes = await _settings.GetAsync<bool>(AttendanceSettings.CalcHalfDayByWorkMinutes);
        var tz = await _tenantTimeZone.GetAsync();
        // 与核算同一口径：该类假勤的口径扣午休才扣，没配口径按不扣算
        var deductLunch = (await _policies.GetListAsync()).GroupBy(p => (p.Kind, p.LeaveType)).ToDictionary(g => g.Key, g => g.First().DeductLunch);

        foreach (var span in spans)
        {
            var days = new Dictionary<DateOnly, UtcInterval>();
            for (var date = span.DateFrom; date <= span.DateTo; date = date.AddDays(1))
            {
                if (!schedules.TryGetValue((span.EmployeeId, date), out var schedule)) continue;
                var shift = schedule.ShiftId is { } sid ? shifts.GetValueOrDefault(sid)?.AsOf(date) : null;
                var (morning, afternoon) = CoverageBuilder.PartsOn(date, span.DateFrom, span.DateTo, span.StartPart, span.EndPart);
                var interval = On(schedule, shift, split, tz, morning, afternoon, checkIns.GetValueOrDefault((span.EmployeeId, date)),
                    deductLunch.GetValueOrDefault((span.Kind, span.LeaveType)), byWorkMinutes);
                if (interval is { } i) days[date] = i;
            }
            result[span.RequestId] = new HalfDayTimes(
                days.TryGetValue(span.DateFrom, out var first) ? first.Start : null,
                days.TryGetValue(span.DateTo, out var last) ? last.End : null,
                days);
        }
        return result;
    }

    /// <summary>某天被覆盖的半天落在班上的起止：只算上班日有班次的日子；自由打卡的半天按次数折算、没有时段，不换算。
    /// 起止收到核算计时长的那部分上：段间空档总不计，午休按口径的扣午休开关，所以显示的时段与「当天计」一致。</summary>
    public static UtcInterval? On(EmployeeDaySchedule schedule, Shift? shift, TimeSpan halfDaySplitTime, TimeZoneInfo tz, bool morning, bool afternoon, DateTime? checkInUtc, bool deductLunch, bool halfDayByWorkMinutes = false)
    {
        if (!morning && !afternoon) return null;
        if (schedule.Kind != DayKind.ScheduledWorkday || shift == null || shift.Type == ShiftType.Free) return null;
        // 标准工作日分钟只影响自由打卡的应出勤，这里用不到
        var t = DayTimeline.Build(schedule, shift, halfDaySplitTime, tz, 0, halfDayByWorkMinutes);
        if (t == null) return null;
        var parts = new List<UtcInterval>();
        if (morning) parts.Add(t.Morning);
        if (afternoon) parts.Add(t.Afternoon);
        if (t.IsFlexible)
        {
            var cover = IntervalSet.From(parts);
            var cov = new Coverage(IntervalSet.Empty, IntervalSet.Empty, cover, new Dictionary<Guid, IntervalSet>());
            NormalizedPunch? checkIn = checkInUtc is { } at ? new NormalizedPunch(Guid.Empty, at) : null;
            t = t.AnchoredAt(FlexibleExpectations.Arrival(t, cov, new[] { new SegmentMatch(0, checkIn, null) }));
            parts.Clear();
            if (morning) parts.Add(t.Morning);
            if (afternoon) parts.Add(t.Afternoon);
        }
        var worked = IntervalSet.From(parts).Intersect(RequestDurations.BaseSet(t, deductLunch));
        if (worked.IsEmpty) return null;
        return new UtcInterval(worked[0].Start, worked[^1].End);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Settlement;

/// <summary>一线对账有差异的天补上班次名与首末卡，HR 在列表里就能看出系统为什么是这个数。</summary>
public class FrontlineDayEvidence : ITransientDependency
{
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IPunchRecordRepository _punches;
    private readonly IShiftRepository _shifts;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public FrontlineDayEvidence(IEmployeeDayScheduleRepository schedules, IPunchRecordRepository punches, IShiftRepository shifts, ITenantTimeZoneProvider tenantTimeZone)
    {
        _schedules = schedules; _punches = punches; _shifts = shifts; _tenantTimeZone = tenantTimeZone;
    }

    public sealed record Evidence(string? ShiftName, DateTime? FirstPunchLocal, DateTime? LastPunchLocal);

    /// <summary>卡按当天的归属窗口取（同加班核对列表）；没排班的天按当地自然日取。</summary>
    public virtual async Task<Dictionary<(Guid EmployeeId, DateOnly Date), Evidence>> LoadAsync(
        IReadOnlyCollection<(Guid EmployeeId, DateOnly Date)> keys, IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), AttendanceDay> days)
    {
        if (keys.Count == 0) return new();
        var tz = await _tenantTimeZone.GetAsync();
        var employeeIds = keys.Select(k => k.EmployeeId).Distinct().ToList();
        var (from, to) = (keys.Min(k => k.Date), keys.Max(k => k.Date));
        var windows = (await _schedules.GetListByEmployeesAsync(employeeIds, from, to)).ToDictionary(s => (s.EmployeeId, s.Date), s => (s.WindowStartUtc, s.WindowEndUtc));
        var spans = keys.Distinct().ToDictionary(k => k, k => windows.TryGetValue(k, out var w)
            ? w : (LocalTime.ToUtc(k.Date, TimeSpan.Zero, tz), LocalTime.ToUtc(k.Date.AddDays(1), TimeSpan.Zero, tz)));
        var punches = (await _punches.GetListByEmployeesAsync(employeeIds, spans.Values.Min(s => s.Item1), spans.Values.Max(s => s.Item2)))
            .Where(p => p.Kind == PunchKind.Normal).ToLookup(p => p.EmployeeId);
        var shiftIds = keys.Select(k => days.GetValueOrDefault(k)?.ShiftId).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        var shifts = shiftIds.Count == 0 ? new Dictionary<Guid, string>() : (await _shifts.GetListByIdsAsync(shiftIds)).ToDictionary(s => s.Id, s => s.Name);

        return spans.ToDictionary(x => x.Key, x =>
        {
            var (start, end) = x.Value;
            var times = punches[x.Key.EmployeeId].Where(p => p.PunchTimeUtc >= start && p.PunchTimeUtc < end).Select(p => p.PunchTimeUtc).ToList();
            var shiftId = days.GetValueOrDefault(x.Key)?.ShiftId;
            return new Evidence(shiftId is { } id ? shifts.GetValueOrDefault(id) : null,
                times.Count > 0 ? LocalTime.ToLocal(times.Min(), tz) : null, times.Count > 0 ? LocalTime.ToLocal(times.Max(), tz) : null);
        });
    }
}

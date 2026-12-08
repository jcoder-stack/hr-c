using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using JcStack.Attendance.Users;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Settlement;

/// <summary>把加班核对的天补上打卡、部门、核对人等展示信息；加班明细页与月报的「加班申请明细」共用，两边的数一致。</summary>
public class OvertimeReviewDtoBuilder : ITransientDependency
{
    private readonly IAttendanceDayRepository _days;
    private readonly IDepartmentRepository _departments;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IPunchRecordRepository _punches;
    private readonly IUserDisplayNameResolver _userNames;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public OvertimeReviewDtoBuilder(IAttendanceDayRepository days, IDepartmentRepository departments, IEmployeeDayScheduleRepository schedules,
        IPunchRecordRepository punches, IUserDisplayNameResolver userNames, ITenantTimeZoneProvider tenantTimeZone)
    {
        _days = days; _departments = departments; _schedules = schedules; _punches = punches; _userNames = userNames; _tenantTimeZone = tenantTimeZone;
    }

    /// <summary>按传入的顺序出行。</summary>
    public virtual async Task<List<OvertimeReviewDto>> BuildAsync(IReadOnlyList<(OvertimeReviewDay Day, Employee? Employee)> rows)
    {
        if (rows.Count == 0) return new List<OvertimeReviewDto>();
        var tz = await _tenantTimeZone.GetAsync();
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var employeeIds = rows.Select(r => r.Day.EmployeeId).Distinct().ToList();
        var (from, to) = (rows.Min(r => r.Day.Date), rows.Max(r => r.Day.Date));
        var windows = (await _schedules.GetListByEmployeesAsync(employeeIds, from, to)).ToDictionary(s => (s.EmployeeId, s.Date), s => (s.WindowStartUtc, s.WindowEndUtc));
        // 没排班的天没有归属窗口，按当地自然日取卡
        (DateTime Start, DateTime End) WindowOf(OvertimeReviewDay d) => windows.TryGetValue((d.EmployeeId, d.Date), out var w)
            ? w : (LocalTime.ToUtc(d.Date, TimeSpan.Zero, tz), LocalTime.ToUtc(d.Date.AddDays(1), TimeSpan.Zero, tz));
        var spans = rows.ToDictionary(r => (r.Day.EmployeeId, r.Day.Date), r => WindowOf(r.Day));
        var punches = (await _punches.GetListByEmployeesAsync(employeeIds, spans.Values.Min(s => s.Start), spans.Values.Max(s => s.End)))
            .Where(p => p.Kind == PunchKind.Normal).ToLookup(p => p.EmployeeId);
        var details = (await _days.GetListByEmployeesAsync(employeeIds, from, to)).Where(x => x.OvertimeDetail != null).ToDictionary(x => (x.EmployeeId, x.Date), x => x.OvertimeDetail!);
        var deciders = rows.Select(r => r.Day.Decision).Where(d => d != null).Select(d => d!.LastModifierId ?? d.CreatorId).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        var names = await _userNames.ResolveAsync(deciders);

        return rows.Select(r =>
        {
            var (d, employee) = (r.Day, r.Employee);
            var span = spans[(d.EmployeeId, d.Date)];
            var times = punches[d.EmployeeId].Where(p => p.PunchTimeUtc >= span.Start && p.PunchTimeUtc < span.End).Select(p => p.PunchTimeUtc).ToList();
            var decider = d.Decision?.LastModifierId ?? d.Decision?.CreatorId;
            var detail = details.GetValueOrDefault((d.EmployeeId, d.Date));
            return new OvertimeReviewDto
            {
                EmployeeId = d.EmployeeId, EmployeeName = employee?.Name ?? string.Empty, WeComAccount = employee?.FindExternalId(ExternalIdProvider.WeCom),
                DepartmentName = employee != null ? DepartmentPathText.Join(employee, departments) : null, PayType = employee?.PayType,
                Date = d.Date, HasRequest = d.Request != null,
                RequestedStartTime = d.Request?.StartTime, RequestedEndTime = d.Request?.EndTime, RequestedMinutes = d.Request?.StatedMinutes,
                Position = d.Request?.Position, Output = d.Request?.Output, Remark = d.Request?.Remark,
                FirstPunchLocal = times.Count > 0 ? LocalTime.ToLocal(times.Min(), tz) : null,
                LastPunchLocal = times.Count > 0 ? LocalTime.ToLocal(times.Max(), tz) : null,
                OvertimeStartTime = detail?.StartTime, OvertimeWholeDay = detail?.WholeDay == true, MeasuredMinutes = detail?.MeasuredMinutes, UnpairedPunchCount = detail?.UnpairedPunches ?? 0,
                SystemMinutes = d.SystemMinutes, EffectiveMinutes = d.Verdict.EffectiveMinutes,
                Confirmed = d.Verdict.Confirmed, Comparison = d.Verdict.Comparison,
                Basis = d.Verdict.Confirmed ? d.Decision?.Basis : null,
                DecidedByName = d.Verdict.Confirmed && decider.HasValue ? names.GetValueOrDefault(decider.Value) : null,
                DecidedAt = d.Verdict.Confirmed ? d.Decision?.LastModificationTime ?? d.Decision?.CreationTime : null
            };
        }).ToList();
    }
}

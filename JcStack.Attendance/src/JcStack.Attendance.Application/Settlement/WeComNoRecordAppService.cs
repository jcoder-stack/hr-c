using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.ChangeTracking;

namespace JcStack.Attendance.Settlement;

/// <summary>企微无打卡记录页：企微没有日报的旷工日，按考勤组、之前的企微规则与起止日期分组；确认走现有的「确认无误」。</summary>
[Authorize(AttendancePermissions.Calculation.Default)]
public class WeComNoRecordAppService : AttendanceAppService, IWeComNoRecordAppService
{
    private readonly PeriodManager _periods;
    private readonly WeComNoRecordFinder _finder;
    private readonly WeComUnwrittenPunchReader _unwritten;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IAttendanceGroupRepository _groups;

    public WeComNoRecordAppService(PeriodManager periods, WeComNoRecordFinder finder, WeComUnwrittenPunchReader unwritten,
        IEmployeeRepository employees, IDepartmentRepository departments, IAttendanceGroupRepository groups)
    {
        _periods = periods; _finder = finder; _unwritten = unwritten; _employees = employees; _departments = departments; _groups = groups;
    }

    [DisableEntityChangeTracking]
    public virtual async Task<WeComNoRecordSummaryDto> GetSummaryAsync(string code)
    {
        var found = await _finder.FindAsync(await _periods.GetRequiredAsync(code));
        return new WeComNoRecordSummaryDto { People = found.PendingPeople, Days = found.PendingDays.Count() };
    }

    [DisableEntityChangeTracking]
    public virtual async Task<ListResultDto<WeComNoRecordGroupDto>> GetListAsync(string code, WeComNoRecordState state = WeComNoRecordState.Pending)
    {
        var period = await _periods.GetRequiredAsync(code);
        var found = await _finder.FindAsync(period);
        var spans = state == WeComNoRecordState.Confirmed ? found.Confirmed : found.Pending;
        if (spans.Count == 0) return new ListResultDto<WeComNoRecordGroupDto>(new List<WeComNoRecordGroupDto>());

        var ids = spans.Select(s => s.EmployeeId).ToHashSet();
        var rules = await _finder.PreviousRulesAsync(spans);
        var unwritten = (await _unwritten.GetAsync(period, ids)).ToLookup(p => (p.EmployeeId, p.Date));
        var employees = (await _employees.GetListByIdsAsync(ids, includeDetails: true)).ToDictionary(e => e.Id);
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var groups = (await _groups.GetListByIdsAsync(spans.Where(s => s.AttendanceGroupId.HasValue).Select(s => s.AttendanceGroupId!.Value).Distinct().ToList())).ToDictionary(g => g.Id);

        WeComNoRecordPersonDto ToPerson(WeComNoRecordSpan span)
        {
            var employee = employees.GetValueOrDefault(span.EmployeeId);
            return new WeComNoRecordPersonDto
            {
                EmployeeId = span.EmployeeId, EmployeeName = employee?.Name ?? string.Empty, WeComAccount = employee?.FindExternalId(ExternalIdProvider.WeCom),
                DepartmentName = employee != null ? DepartmentPathText.Join(employee, departments) : null,
                Dates = span.Dates.ToList(),
                UnwrittenPunches = span.Dates.SelectMany(d => unwritten[(span.EmployeeId, d)]).Select(p => new WeComUnwrittenPunchDto { Date = p.Date, TimeLocal = p.TimeLocal }).ToList()
            };
        }

        var items = spans.GroupBy(s => (s.AttendanceGroupId, Rule: rules.GetValueOrDefault((s.EmployeeId, s.From)), s.From, s.To, s.Ongoing))
            .Select(g => new WeComNoRecordGroupDto
            {
                AttendanceGroupId = g.Key.AttendanceGroupId,
                AttendanceGroupName = g.Key.AttendanceGroupId is { } groupId ? groups.GetValueOrDefault(groupId)?.AsOf(g.Key.From).Name : null,
                PreviousRuleName = g.Key.Rule?.Name, PreviousRuleId = g.Key.Rule?.WeComRuleId,
                From = g.Key.From, To = g.Key.To, Ongoing = g.Key.Ongoing,
                People = g.Select(ToPerson).OrderBy(p => p.EmployeeName, StringComparer.Ordinal).ThenBy(p => p.EmployeeId).ToList()
            })
            .OrderBy(g => g.From).ThenBy(g => g.AttendanceGroupName, StringComparer.Ordinal).ThenBy(g => g.To).ThenBy(g => g.PreviousRuleName, StringComparer.Ordinal).ToList();
        return new ListResultDto<WeComNoRecordGroupDto>(items);
    }
}

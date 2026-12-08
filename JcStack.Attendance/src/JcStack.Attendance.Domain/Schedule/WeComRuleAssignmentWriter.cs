using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Schedule;

/// <summary>按规则段与规则对应表重新生成企微规则来源的分配，并把有变化的员工排班重排入队。</summary>
public class WeComRuleAssignmentWriter : DomainService
{
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IEmployeeRuleSpanRepository _spans;
    private readonly RuleNameMatcher _ruleNames;
    private readonly IClosedPeriodGuard _closedPeriods;
    private readonly ScheduleRegenerationRequester _regeneration;

    public WeComRuleAssignmentWriter(IEmployeeAssignmentRepository assignments, IEmployeeRuleSpanRepository spans, RuleNameMatcher ruleNames,
        IClosedPeriodGuard closedPeriods, ScheduleRegenerationRequester regeneration)
    {
        _assignments = assignments; _spans = spans; _ruleNames = ruleNames; _closedPeriods = closedPeriods; _regeneration = regeneration;
    }

    /// <summary>从 <paramref name="from"/> 起重写（封账日期一律跳过：封账后的排班与结果已定格），返回分配有变化的员工。</summary>
    public virtual async Task<IReadOnlyList<Guid>> RegenerateAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, CancellationToken cancellationToken = default)
    {
        if (employeeIds.Count == 0) return Array.Empty<Guid>();
        var ids = employeeIds.Distinct().ToList();

        var closed = await _closedPeriods.GetClosedRangesAsync(DateOnly.MinValue, DateOnly.MaxValue);
        var rewriteFrom = closed.Count > 0 && closed.Max(r => r.To) is var lastClosed && lastClosed >= from ? lastClosed.AddDays(1) : from;

        var mappings = await _ruleNames.LoadAsync(cancellationToken);
        var spans = (await _spans.GetListByEmployeesAsync(ids, cancellationToken)).ToLookup(s => s.EmployeeId);
        var existing = (await _assignments.GetListByEmployeesInRangeAsync(ids, DateOnly.MinValue, DateOnly.MaxValue, cancellationToken))
            .Where(a => a.Source == AssignmentSource.WeComRule).ToLookup(a => a.EmployeeId);

        var affected = new List<Guid>();
        foreach (var employeeId in ids)
        {
            var rows = existing[employeeId].ToDictionary(a => a.Id);
            var current = rows.Values.Select(a => new AssignmentSegment(a.Id, a.AttendanceGroupId, a.EffectiveDate, a.ExpiryDate)).ToList();
            var changes = AssignmentSegments.Diff(current, WeComRuleAssignmentPlanner.Plan(rows.Values.ToList(), spans[employeeId].ToList(), mappings, rewriteFrom));
            if (changes.Count == 0) continue;

            affected.Add(employeeId);
            await AssignmentSegments.ApplyAsync(_assignments, changes, rows, c => new EmployeeAssignment(GuidGenerator.Create(), CurrentTenant.Id, employeeId, c.GroupId,
                c.From, c.To, AssignmentSource.WeComRule, ruleId: null));
        }

        await _regeneration.RequestAsync(affected, rewriteFrom, null);
        return affected;
    }
}

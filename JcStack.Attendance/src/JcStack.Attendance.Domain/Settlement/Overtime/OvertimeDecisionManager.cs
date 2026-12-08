using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Request;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Settlement;

/// <summary>一条待写入的核对决定。</summary>
public sealed record OvertimeDecisionInput(Guid EmployeeId, DateOnly Date, OvertimeDecisionBasis Basis, int? ManualMinutes = null);

/// <summary>写入与撤销加班核对决定。已封账的周期不能动；「以申请为准」只能用于有加班申请的天。</summary>
public class OvertimeDecisionManager : DomainService
{
    private readonly IOvertimeDecisionRepository _decisions;
    private readonly IOvertimeRequestRepository _requests;
    private readonly IClosedPeriodGuard _closedPeriods;

    public OvertimeDecisionManager(IOvertimeDecisionRepository decisions, IOvertimeRequestRepository requests, IClosedPeriodGuard closedPeriods)
    {
        _decisions = decisions; _requests = requests; _closedPeriods = closedPeriods;
    }

    /// <summary>逐条写入，同一人同一天已有决定的就地改。</summary>
    public virtual async Task DecideAsync(IReadOnlyCollection<OvertimeDecisionInput> inputs)
    {
        if (inputs.Count == 0) return;
        var (from, to, employeeIds) = await GuardAsync(inputs.Select(i => (i.EmployeeId, i.Date)).ToList());
        var requested = inputs.Any(i => i.Basis == OvertimeDecisionBasis.Application)
            ? (await _requests.GetListAsync(employeeIds, from, to)).Select(r => (r.EmployeeId, r.Date)).ToHashSet()
            : new HashSet<(Guid, DateOnly)>();
        var existing = (await _decisions.GetListAsync(employeeIds, from, to)).ToDictionary(d => (d.EmployeeId, d.Date));
        foreach (var input in inputs.GroupBy(i => (i.EmployeeId, i.Date)).Select(g => g.Last()))
        {
            if (input.Basis == OvertimeDecisionBasis.Application && !requested.Contains((input.EmployeeId, input.Date)))
                throw new BusinessException(AttendanceErrorCodes.OvertimeDecisionWithoutRequest).WithData("Date", input.Date.ToString("yyyy-MM-dd"));
            if (existing.TryGetValue((input.EmployeeId, input.Date), out var decision))
            {
                decision.Decide(input.Basis, input.ManualMinutes);
                await _decisions.UpdateAsync(decision, autoSave: true);
            }
            else await _decisions.InsertAsync(new OvertimeDecision(GuidGenerator.Create(), CurrentTenant.Id, input.EmployeeId, input.Date, input.Basis, input.ManualMinutes), autoSave: true);
        }
    }

    /// <summary>撤销这些天的决定，回到没核对；本来就没核对的天略过。</summary>
    public virtual async Task RevokeAsync(IReadOnlyCollection<(Guid EmployeeId, DateOnly Date)> days)
    {
        if (days.Count == 0) return;
        var (from, to, employeeIds) = await GuardAsync(days);
        var wanted = days.ToHashSet();
        var hits = (await _decisions.GetListAsync(employeeIds, from, to)).Where(d => wanted.Contains((d.EmployeeId, d.Date))).ToList();
        if (hits.Count > 0) await _decisions.DeleteManyAsync(hits, autoSave: true);
    }

    private async Task<(DateOnly From, DateOnly To, List<Guid> EmployeeIds)> GuardAsync(IReadOnlyCollection<(Guid EmployeeId, DateOnly Date)> days)
    {
        var (from, to) = (days.Min(d => d.Date), days.Max(d => d.Date));
        var closed = await _closedPeriods.GetClosedRangesAsync(from, to);
        foreach (var day in days.Select(d => d.Date).Distinct())
            if (closed.FirstIntersecting(day, day) is { } hit)
                throw new BusinessException(AttendanceErrorCodes.PeriodClosed).WithData("Code", hit.Code);
        return (from, to, days.Select(d => d.EmployeeId).Distinct().ToList());
    }
}

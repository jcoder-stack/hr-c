using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Settlement;

/// <summary>一个人一天的加班核对行：系统加班、加班申请（可无）、核对决定（可无）与由此得出的结论。</summary>
public sealed record OvertimeReviewDay(Guid EmployeeId, DateOnly Date, int SystemMinutes, OvertimeRequest? Request, OvertimeDecision? Decision, OvertimeVerdict Verdict);

/// <summary>把日结果里的系统加班、加班申请单与核对决定按人和日期并到一起。月度汇总、单人现算、加班核对列表与月报都从这里取，口径只有一处。</summary>
public class OvertimeReviewLoader : DomainService
{
    private readonly IOvertimeRequestRepository _requests;
    private readonly IOvertimeDecisionRepository _decisions;
    public OvertimeReviewLoader(IOvertimeRequestRepository requests, IOvertimeDecisionRepository decisions)
    {
        _requests = requests; _decisions = decisions;
    }

    /// <summary>列出有系统加班、有申请或有决定的每一天。<paramref name="employeeIds"/> 为空即不限员工；<paramref name="days"/> 是同一范围的日结果。
    /// <paramref name="clerkMinutes"/> 是已算好的文员加班，为空时自己去取。</summary>
    public virtual async Task<List<OvertimeReviewDay>> LoadAsync(IReadOnlyCollection<Guid>? employeeIds, DateOnly from, DateOnly to, IEnumerable<AttendanceDay> days,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), int>? clerkMinutes = null)
        => Combine(days.Select(d => new DayOvertime(d.EmployeeId, d.Date, d.Figures.OvertimeMinutes)), await _requests.GetListAsync(employeeIds, from, to), await _decisions.GetListAsync(employeeIds, from, to),
            clerkMinutes ?? await ClerkMinutesAsync(employeeIds, from, to));

    /// <summary>这批人各自逐日计入月报的加班分钟：HR 定了的按定的依据，没定的按系统数。没有任何加班的人不在表里。</summary>
    public virtual async Task<Dictionary<Guid, IReadOnlyDictionary<DateOnly, int>>> GetEffectiveMinutesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, IEnumerable<AttendanceDay> days)
        => (await LoadAsync(employeeIds, from, to, days)).GroupBy(d => d.EmployeeId)
            .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<DateOnly, int>)g.ToDictionary(d => d.Date, d => d.Verdict.EffectiveMinutes));

    /// <summary>不带日结果的重载：<paramref name="system"/> 是这个范围里系统加班大于 0 的天。</summary>
    public virtual async Task<List<OvertimeReviewDay>> LoadAsync(IReadOnlyCollection<Guid>? employeeIds, DateOnly from, DateOnly to, IEnumerable<DayOvertime> system,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), int>? clerkMinutes = null)
        => Combine(system, await _requests.GetListAsync(employeeIds, from, to), await _decisions.GetListAsync(employeeIds, from, to), clerkMinutes ?? await ClerkMinutesAsync(employeeIds, from, to));

    private async Task<IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), int>> ClerkMinutesAsync(IReadOnlyCollection<Guid>? employeeIds, DateOnly from, DateOnly to)
        => LazyServiceProvider.LazyGetService<IClerkOvertimeSource>() is { } source
            ? await source.GetMinutesAsync(employeeIds, from, to)
            : new Dictionary<(Guid, DateOnly), int>();

    public static List<OvertimeReviewDay> Combine(IEnumerable<DayOvertime> days, IEnumerable<OvertimeRequest> requests, IEnumerable<OvertimeDecision> decisions,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), int>? clerkMinutes = null)
    {
        var system = days.Where(d => d.Minutes > 0).ToDictionary(d => (d.EmployeeId, d.Date), d => d.Minutes);
        var requestByDay = requests.ToDictionary(r => (r.EmployeeId, r.Date));
        var decisionByDay = decisions.ToDictionary(d => (d.EmployeeId, d.Date));
        return system.Keys.Concat(requestByDay.Keys).Concat(decisionByDay.Keys).Distinct()
            .Select(key =>
            {
                var minutes = system.GetValueOrDefault(key);
                var (request, decision) = (requestByDay.GetValueOrDefault(key), decisionByDay.GetValueOrDefault(key));
                return new OvertimeReviewDay(key.EmployeeId, key.Date, minutes, request, decision,
                    OvertimeReconciler.Resolve(minutes, request?.StatedMinutes, decision?.Basis, decision?.ManualMinutes, clerkMinutes != null && clerkMinutes.TryGetValue(key, out var clerk) ? clerk : null));
            })
            .OrderBy(d => d.Date).ThenBy(d => d.EmployeeId).ToList();
    }
}

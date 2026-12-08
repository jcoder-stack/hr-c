using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

/// <summary>按申请种类（请假按假别）取申请口径，核算与解释共用；没配置返回空，不替业务方补默认值。</summary>
public sealed class RequestDurationPolicies
{
    public RequestDurationPolicies(IEnumerable<RequestPolicy> policies)
    {
        var list = policies.ToList();
        LeaveRules = list.Where(p => p.Kind == RequestKind.Leave).ToDictionary(p => p.LeaveType!.Value, p => new LeaveRule(p.ToDurationPolicy(), p.DurationBasis));
        Outing = list.FirstOrDefault(p => p.Kind == RequestKind.Outing)?.ToDurationPolicy();
        BusinessTrip = list.FirstOrDefault(p => p.Kind == RequestKind.BusinessTrip)?.ToDurationPolicy();
    }

    public IReadOnlyDictionary<LeaveType, LeaveRule> LeaveRules { get; }
    public DurationPolicy? Outing { get; }
    public DurationPolicy? BusinessTrip { get; }

    public DurationPolicy? For(AppliedRequestKind kind, LeaveType? leaveType) => kind switch
    {
        AppliedRequestKind.Leave => leaveType.HasValue && LeaveRules.TryGetValue(leaveType.Value, out var rule) ? rule.Duration : null,
        AppliedRequestKind.Outing => Outing,
        _ => BusinessTrip
    };
}

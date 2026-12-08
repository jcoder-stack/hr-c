using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using JcStack.Attendance.Request;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Settlement;

/// <summary>
/// 覆盖每一天的审批中单据类型，按「请假、外出、出差、补卡」的顺序用「、」连起来。审批中的单不参与核算，
/// HR 处理异常、豁免旷工前要知道这天可能还会被一张单改判。
/// </summary>
public class PendingRequestKinds : ITransientDependency
{
    private static readonly string[] Order = { "请假", "外出", "出差", "补卡" };

    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly IMakeupRequestRepository _makeups;

    public PendingRequestKinds(ILeaveRequestRepository leaves, IOutingRequestRepository outings, IBusinessTripRequestRepository trips, IMakeupRequestRepository makeups)
    {
        _leaves = leaves; _outings = outings; _trips = trips; _makeups = makeups;
    }

    public virtual async Task<Dictionary<(Guid EmployeeId, DateOnly Date), string>> LoadAsync(List<Guid> employeeIds, DateOnly from, DateOnly to)
    {
        var spans = new List<(Guid EmployeeId, DateOnly From, DateOnly To, string Kind)>();
        spans.AddRange((await _leaves.GetListAsync(null, from, to, ImportedRequestStatus.Pending, employeeIds)).Select(r => (r.EmployeeId, r.DateFrom, r.DateTo, "请假")));
        spans.AddRange((await _outings.GetListAsync(null, from, to, ImportedRequestStatus.Pending, employeeIds)).Select(r => (r.EmployeeId, r.DateFrom, r.DateTo, "外出")));
        spans.AddRange((await _trips.GetListAsync(null, from, to, ImportedRequestStatus.Pending, employeeIds)).Select(r => (r.EmployeeId, r.DateFrom, r.DateTo, "出差")));
        spans.AddRange((await _makeups.GetListAsync(null, from, to, ImportedRequestStatus.Pending, employeeIds)).Select(r => (r.EmployeeId, r.Date, r.Date, "补卡")));

        var kinds = new Dictionary<(Guid, DateOnly), HashSet<string>>();
        foreach (var span in spans)
            for (var date = span.From > from ? span.From : from; date <= span.To && date <= to; date = date.AddDays(1))
            {
                if (!kinds.TryGetValue((span.EmployeeId, date), out var set)) kinds[(span.EmployeeId, date)] = set = new HashSet<string>();
                set.Add(span.Kind);
            }
        return kinds.ToDictionary(kv => kv.Key, kv => string.Join("、", Order.Where(kv.Value.Contains)));
    }
}

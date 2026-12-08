using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;
using Volo.Abp.Domain.Values;

namespace JcStack.Attendance.Settlement;

public class SummaryLeaveByType : ValueObject
{
    public virtual LeaveType LeaveType { get; private set; }
    public virtual int Minutes { get; private set; }
    public virtual decimal Days { get; private set; }

    protected SummaryLeaveByType() { }
    public SummaryLeaveByType(LeaveTypeMinutes m) { LeaveType = m.LeaveType; Minutes = m.Minutes; Days = m.Days; }
    public virtual LeaveTypeMinutes ToOutcome() => new(LeaveType, Minutes, Days);
    protected override IEnumerable<object> GetAtomicValues() { yield return LeaveType; yield return Minutes; yield return Days; }

    // ABP 的 ValueObject 只提供 ValueEquals，不覆写 Equals/GetHashCode，需自行接入才能让 SequenceEqual 等按值比较
    public override bool Equals(object? obj) => obj != null && ValueEquals(obj);
    public override int GetHashCode() => GetAtomicValues().Aggregate(17, (hash, v) => hash * 31 + (v?.GetHashCode() ?? 0));
}

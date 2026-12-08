using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp.Domain.Values;

namespace JcStack.Attendance.Calculation;

public class SegmentResult : ValueObject
{
    public virtual int Index { get; private set; }
    public virtual DateTime PlannedStartUtc { get; private set; }
    public virtual DateTime PlannedEndUtc { get; private set; }
    public virtual DateTime ExpectedStartUtc { get; private set; }
    public virtual DateTime ExpectedEndUtc { get; private set; }
    public virtual DateTime? CheckInUtc { get; private set; }
    public virtual DateTime? CheckOutUtc { get; private set; }
    public virtual int WorkMinutes { get; private set; }
    public virtual int ArrivalDelayMinutes { get; private set; }
    public virtual int DepartureAdvanceMinutes { get; private set; }
    public virtual int LateMinutes { get; private set; }
    public virtual int EarlyLeaveMinutes { get; private set; }
    public virtual int AbsentMinutes { get; private set; }
    public virtual AttendanceIssueFlags Flags { get; private set; }

    protected SegmentResult() { }

    public SegmentResult(SegmentOutcome o)
    {
        Index = o.Index; PlannedStartUtc = o.PlannedStartUtc; PlannedEndUtc = o.PlannedEndUtc; ExpectedStartUtc = o.ExpectedStartUtc; ExpectedEndUtc = o.ExpectedEndUtc;
        CheckInUtc = o.CheckInUtc; CheckOutUtc = o.CheckOutUtc; WorkMinutes = o.WorkMinutes; ArrivalDelayMinutes = o.ArrivalDelayMinutes; DepartureAdvanceMinutes = o.DepartureAdvanceMinutes;
        LateMinutes = o.LateMinutes; EarlyLeaveMinutes = o.EarlyLeaveMinutes; AbsentMinutes = o.AbsentMinutes; Flags = o.Flags;
    }

    public virtual SegmentOutcome ToOutcome() => new(Index, PlannedStartUtc, PlannedEndUtc, ExpectedStartUtc, ExpectedEndUtc, CheckInUtc, CheckOutUtc, WorkMinutes,
        ArrivalDelayMinutes, DepartureAdvanceMinutes, LateMinutes, EarlyLeaveMinutes, AbsentMinutes, Flags);

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Index; yield return PlannedStartUtc; yield return PlannedEndUtc; yield return ExpectedStartUtc; yield return ExpectedEndUtc;
        yield return CheckInUtc!; yield return CheckOutUtc!; yield return WorkMinutes; yield return ArrivalDelayMinutes; yield return DepartureAdvanceMinutes;
        yield return LateMinutes; yield return EarlyLeaveMinutes; yield return AbsentMinutes; yield return Flags;
    }

    // ABP 的 ValueObject 只提供 ValueEquals，不覆写 Equals/GetHashCode，需自行接入才能让 SequenceEqual 等按值比较
    public override bool Equals(object? obj) => obj != null && ValueEquals(obj);
    public override int GetHashCode() => GetAtomicValues().Aggregate(17, (hash, v) => hash * 31 + (v?.GetHashCode() ?? 0));
}

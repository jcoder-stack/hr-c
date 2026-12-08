using System;
using System.Collections.Generic;
using Volo.Abp;
using Volo.Abp.Domain.Values;

namespace JcStack.Attendance.Policy;

public class CheckInSegment : ValueObject
{
    public virtual int Index { get; private set; }
    public virtual TimeSpan Start { get; private set; }
    public virtual TimeSpan End { get; private set; }

    protected CheckInSegment() { }

    public CheckInSegment(int index, TimeSpan start, TimeSpan end)
    {
        if (index < 0 || start < TimeSpan.Zero || end <= start || end > TimeSpan.FromHours(48))
            throw new BusinessException(AttendanceErrorCodes.ShiftSegmentsInvalid).WithData("Index", index);

        Index = index;
        Start = start;
        End = end;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Index;
        yield return Start;
        yield return End;
    }
}

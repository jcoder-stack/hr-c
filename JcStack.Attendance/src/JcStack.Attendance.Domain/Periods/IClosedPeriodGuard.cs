using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace JcStack.Attendance.Periods;

public interface IClosedPeriodGuard
{
    Task<IReadOnlyList<ClosedRange>> GetClosedRangesAsync(DateOnly from, DateOnly to);
    Task ThrowIfIntersectsAsync(DateOnly from, DateOnly to);
}

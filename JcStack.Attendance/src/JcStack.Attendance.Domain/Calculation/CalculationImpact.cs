using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Calculation;

/// <summary>一次配置改动会改写的已核算结果规模。<see cref="Days"/> 为 0 即没有任何已出数的结果受影响。</summary>
public sealed record CalculationImpact(int Days, int Employees, DateOnly? From, DateOnly? To, IReadOnlyList<Guid> EmployeeIds)
{
    public static readonly CalculationImpact None = new(0, 0, null, null, Array.Empty<Guid>());
    public bool IsEmpty => Days == 0;
}

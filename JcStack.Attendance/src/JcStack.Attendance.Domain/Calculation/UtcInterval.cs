using System;

namespace JcStack.Attendance.Calculation;

/// <summary>半开区间 [Start, End)，UTC。</summary>
public readonly record struct UtcInterval(DateTime Start, DateTime End)
{
    public bool IsEmpty => End <= Start;
    public int Minutes => IsEmpty ? 0 : (int)Math.Round((End - Start).TotalMinutes);
    public bool Contains(DateTime t) => t >= Start && t < End;
    public UtcInterval Intersect(UtcInterval o) => new(Start > o.Start ? Start : o.Start, End < o.End ? End : o.End);
}

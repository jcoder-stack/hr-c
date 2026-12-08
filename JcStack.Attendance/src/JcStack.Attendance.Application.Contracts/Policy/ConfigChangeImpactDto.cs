using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Policy;

/// <summary>保存这份改动会改写多少条已核算的结果。<see cref="ChangedFields"/> 为空即这次改动不影响判定，
/// 其余字段一律为 0 / null。</summary>
[Serializable]
public class ConfigChangeImpactDto
{
    public List<string> ChangedFields { get; set; } = new();
    public int Days { get; set; }
    public int Employees { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}

/// <summary>这个周期的重算没排上，以及为什么。</summary>
[Serializable]
public class SkippedPeriodDto
{
    public string PeriodCode { get; set; } = null!;
    public string Reason { get; set; } = null!;
}

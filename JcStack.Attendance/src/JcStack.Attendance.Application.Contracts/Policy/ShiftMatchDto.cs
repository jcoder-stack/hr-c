using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Policy;

[Serializable]
public class ShiftMatchDto
{
    public List<ShiftMatchCandidateDto> Candidates { get; set; } = new();
}

/// <summary>时段为相对当天零点的偏移，左闭右开，可超过 24 小时表示跨零点。</summary>
[Serializable]
public class ShiftMatchCandidateDto
{
    public Guid ShiftId { get; set; }
    public TimeSpan WindowStart { get; set; }
    public TimeSpan WindowEnd { get; set; }
}

using System;
using System.Collections.Generic;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Settlement;

/// <summary>按实际打卡看这天上的班：日 / 夜 / 不标，上班时段（本地 HH:mm，下班卡晚几天），没配上对的卡。</summary>
[Serializable]
public class ActualShiftDto
{
    public ActualShiftLabel? Label { get; set; }
    public string? StartLocal { get; set; }
    public string? EndLocal { get; set; }
    public int EndDayOffset { get; set; }
    public List<UnpairedPunchDto> Unpaired { get; set; } = new();
}

[Serializable]
public class UnpairedPunchDto
{
    public DateTime AtLocal { get; set; }
    public PunchType? Side { get; set; }
}

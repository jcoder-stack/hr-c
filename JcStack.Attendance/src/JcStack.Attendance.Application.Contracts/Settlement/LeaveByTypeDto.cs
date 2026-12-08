using System;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class LeaveByTypeDto
{
    public LeaveType LeaveType { get; set; }
    public int Minutes { get; set; }
    public decimal Days { get; set; }
}

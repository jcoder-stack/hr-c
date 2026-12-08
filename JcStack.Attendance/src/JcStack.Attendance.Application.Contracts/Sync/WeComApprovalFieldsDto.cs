using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Sync;

/// <summary>各类审批单里承载事由、类别、地点、目的地的企微控件 ID；每项可配多个，按顺序取第一个有值的，空列表即不映射。</summary>
[Serializable]
public class WeComApprovalFieldsDto
{
    public List<string> LeaveReason { get; set; } = [];
    public List<string> LeaveCategory { get; set; } = [];
    public List<string> OutingReason { get; set; } = [];
    public List<string> OutingLocation { get; set; } = [];
    public List<string> TripReason { get; set; } = [];
    public List<string> TripDestination { get; set; } = [];
    public List<string> MakeupReason { get; set; } = [];
}

using System;
using System.Collections.Generic;
using JcStack.Attendance.Request;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Import;

[Serializable]
public class LeaveTypeMapDto : ExtensibleObject
{
    /// <summary>键为企微「请假类型」原文。</summary>
    public Dictionary<string, LeaveType> Map { get; set; } = new();
}

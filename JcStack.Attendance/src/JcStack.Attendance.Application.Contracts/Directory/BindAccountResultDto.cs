using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Directory;

[Serializable]
public class BindAccountResultDto
{
    public int Created { get; set; }
    public int Updated { get; set; }
    public int SkippedClosed { get; set; }
    public int SkippedOther { get; set; }
    public List<Guid> BatchIds { get; set; } = new();
}

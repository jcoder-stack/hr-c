using System;

namespace JcStack.Attendance.Directory;

[Serializable]
public class EmploymentSpanDto
{
    public DateOnly? HireDate { get; set; }
    /// <summary>为空表示这一段仍在职。</summary>
    public DateOnly? LeaveDate { get; set; }
}

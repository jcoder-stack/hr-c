using System;

namespace JcStack.Attendance.Directory;

[Serializable]
public class EmployeeExternalIdDto
{
    public ExternalIdProvider Provider { get; set; }
    public string Value { get; set; } = null!;
    public ExternalIdBindingSource BindingSource { get; set; }
    public string? MatchedName { get; set; }
    public DateTime? BoundAt { get; set; }
}

using System;

namespace JcStack.Attendance.Directory;

[Serializable]
public class GetDepartmentListInput
{
    /// <summary>关键字，匹配部门名称或编码。</summary>
    public string? Filter { get; set; }
}

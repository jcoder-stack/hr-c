using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Directory;

/// <summary>员工归属的一个部门，及其从根到叶的名称路径。</summary>
[Serializable]
public class EmployeeDepartmentDto
{
    public Guid DepartmentId { get; set; }
    public List<string> Path { get; set; } = new();
}

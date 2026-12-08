using System;

namespace JcStack.Attendance.Directory;

/// <summary>登记返聘：只带返聘入职日期，姓名、部门等仍以企微花名册为准。</summary>
[Serializable]
public class RehireEmployeeDto
{
    public DateOnly HireDate { get; set; }
}

using System;

namespace JcStack.Attendance.Directory;

/// <summary>登记离职日期。刻意只带这一个字段：OA 的离职流程回写与逐日页的按钮都不该顺带覆盖姓名、部门与外部 ID。</summary>
[Serializable]
public class TerminateEmployeeDto
{
    public DateOnly LeaveDate { get; set; }
}

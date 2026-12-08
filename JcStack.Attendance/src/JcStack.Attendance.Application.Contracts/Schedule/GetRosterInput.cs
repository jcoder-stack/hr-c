using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class GetRosterInput
{
    public Guid? DepartmentId { get; set; }
    /// <summary>按人找：姓名、工号或企微账号包含这段文字；可与部门同时给，只给它时跨全部部门找。</summary>
    [StringLength(AttendanceConsts.MaxNameLength)]
    public string? Filter { get; set; }
    public List<Guid> EmployeeIds { get; set; } = new();
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
}

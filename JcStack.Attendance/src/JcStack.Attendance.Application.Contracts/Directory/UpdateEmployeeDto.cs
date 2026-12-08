using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Directory;

/// <summary>姓名、部门、职务、入离职日期与状态以企微花名册为准，只能经导入修改；这里只剩系统自有字段。</summary>
[Serializable]
public class UpdateEmployeeDto : ExtensibleObject
{
    [StringLength(AttendanceConsts.MaxCodeLength)]
    public string? EmployeeNo { get; set; }

    public List<EmployeeExternalIdDto> ExternalIds { get; set; } = new();
}

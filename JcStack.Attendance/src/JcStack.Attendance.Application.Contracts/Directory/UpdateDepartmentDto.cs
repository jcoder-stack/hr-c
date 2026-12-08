using System;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Directory;

/// <summary>部门名称与层级以企微花名册为准；编码是系统内部用的，可以改。</summary>
[Serializable]
public class UpdateDepartmentDto : ExtensibleObject
{
    [StringLength(AttendanceConsts.MaxCodeLength)]
    public string? Code { get; set; }
}

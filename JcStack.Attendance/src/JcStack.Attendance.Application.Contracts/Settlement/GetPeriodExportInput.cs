using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class GetPeriodExportInput
{
    /// <summary>部门筛选，多个部门取并集；为空表示不限部门。</summary>
    public List<Guid> DepartmentIds { get; set; } = new();
    public bool IncludeSubDepartments { get; set; } = true;
    /// <summary>考勤组筛选：周期内有该组生效分配的员工；与部门筛选同时给出时取交集。</summary>
    public Guid? AttendanceGroupId { get; set; }
    /// <summary>多选考勤组，取并集；与 <see cref="AttendanceGroupId"/> 合并生效。</summary>
    public List<Guid> AttendanceGroupIds { get; set; } = new();
    /// <summary>只导出这一个员工，供个人考勤页使用；与其它筛选同时给出时取交集。</summary>
    public Guid? EmployeeId { get; set; }
    /// <summary>xlsx（月度汇总、HR 月报、逐日明细等多张表）或 csv（月度汇总单表）。</summary>
    public string Format { get; set; } = "xlsx";
}

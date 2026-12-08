using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class CreateUpdateAssignmentRuleDto : ExtensibleObject
{
    [Required]
    public Guid AttendanceGroupId { get; set; }

    /// <summary>人群来自部门还是标签，二者恰有一个有值。</summary>
    public Guid? DepartmentId { get; set; }

    public Guid? TagId { get; set; }

    /// <summary>同类规则之间的次序，高的赢。0 表示没人排过次序，同档即冲突（标签）或需要额外裁定（部门）。
    /// 一般由「让这条优先」接口改，不建议直接填。</summary>
    public int Priority { get; set; }

    /// <summary>仅部门目标有意义：标签的子部门归属记在标签自己的部门成员行上。</summary>
    public bool IncludeSubDepartments { get; set; }
    public DateOnly EffectiveDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public List<Guid> ExcludedEmployeeIds { get; set; } = new();
}

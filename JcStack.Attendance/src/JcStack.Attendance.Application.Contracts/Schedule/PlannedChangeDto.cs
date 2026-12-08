using System;

namespace JcStack.Attendance.Schedule;

/// <summary>对账计划里的一条变更，带上供人阅读的姓名、工号与考勤组名。</summary>
[Serializable]
public class PlannedChangeDto
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? EmployeeNo { get; set; }
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
    public PlannedChangeKind Kind { get; set; }
    public Guid? AssignmentId { get; set; }
    public Guid? FromGroupId { get; set; }
    public string? FromGroupName { get; set; }
    public Guid? ToGroupId { get; set; }
    public string? ToGroupName { get; set; }
    public DateOnly From { get; set; }
    public DateOnly? To { get; set; }
    public ChangeReason Reason { get; set; }

    /// <summary>这一行真正改动的日子（新建的区间、撤销的整段、关掉时收回的那段、改失效日时新旧失效日之间那段）里，
    /// 有手工或花名册分配（来源优先级高于规则）时取其中最高的来源；没有则为空。只在执行前的预览里填写。</summary>
    public AssignmentSource? ShadowedBy { get; set; }

    /// <summary>改动的日子里被手工或花名册分配覆盖的天数，重叠的日子只算一次；改动的日子一律截到排班地平线为止。</summary>
    public int ShadowedDays { get; set; }

    /// <summary>改动的每一天都被更高来源覆盖：这次改动不会让这个人换组，也不需要为他重算。</summary>
    public bool ShadowedFully { get; set; }
}

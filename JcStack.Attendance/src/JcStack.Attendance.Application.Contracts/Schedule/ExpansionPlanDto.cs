using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Schedule;

/// <summary>执行前的对账计划：三类条数与逐人变化。<see cref="RuleId"/> 为空表示这是多条规则合并出来的计划。</summary>
[Serializable]
public class ExpansionPlanDto
{
    public Guid? RuleId { get; set; }
    public int Created { get; set; }
    public int Updated { get; set; }
    public int Closed { get; set; }
    public List<PlannedChangeDto> Changes { get; set; } = new();

    /// <summary>同时落在多条同档、指向不同考勤组的同类规则下、因而被跳过的员工。保存不会被拦下，这些人不会长出这一类的新分配。</summary>
    public List<RuleConflictDto> Conflicts { get; set; } = new();

    /// <summary>保存这条部门规则会让多少条更具体、优先级更低的其它部门规则丢掉至少一名成员——
    /// 提高父级规则的优先级等于整体压过下级，HR 保存前必须看到这个数。仅部门目标计算，标签目标恒为 0。</summary>
    public int OverriddenMoreSpecificRules { get; set; }

    /// <summary>保存后新增的冲突人数：草稿计划里的冲突人数，减去这条规则改动前库里已有的冲突人数（下限 0）。
    /// 新建规则没有「改动前」，即为草稿冲突人数本身。</summary>
    public int NewConflictEmployees { get; set; }
}

/// <summary>一名员工命中的多条冲突规则，带上供人阅读的姓名与规则指向的考勤组名。</summary>
[Serializable]
public class RuleConflictDto
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? EmployeeNo { get; set; }
    public string? WeComAccount { get; set; }
    /// <summary>同时覆盖这个人的那几条规则，按优先级降序。前端据此把「让某条优先」渲染成具体动作。</summary>
    public List<ConflictingRuleDto> Rules { get; set; } = new();
}

/// <summary>冲突中的一条规则：它挂在哪（部门路径或标签名）、指向哪个考勤组、排在第几档。</summary>
[Serializable]
public class ConflictingRuleDto
{
    public Guid RuleId { get; set; }
    /// <summary>部门规则为所挂部门的路径，标签规则为标签名。</summary>
    public string? TargetName { get; set; }
    public Guid AttendanceGroupId { get; set; }
    public string? AttendanceGroupName { get; set; }
    public int Priority { get; set; }

    /// <summary>这条就是正在预览的规则。新建时它还没入库，前端拿不到它的 Id 来认人，
    /// 只能由服务端点出来——否则「让本规则优先」与「让对方优先」分不清是哪一边。</summary>
    public bool IsTarget { get; set; }
}

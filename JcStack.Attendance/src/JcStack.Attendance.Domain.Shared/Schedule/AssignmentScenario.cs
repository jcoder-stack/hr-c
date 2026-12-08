namespace JcStack.Attendance.Schedule;

/// <summary>分配页按场景找人：每个取值是一类需要人去处理的状态。</summary>
public enum AssignmentScenario
{
    /// <summary>今天没有任何分配（落到默认组也算没有）。</summary>
    NoAssignment = 0,
    /// <summary>被覆盖其部门的规则排除，又没有手工分配顶上。</summary>
    ExcludedWithoutManual = 1,
    /// <summary>今天手工分配与规则分配并存，手工压住了规则。</summary>
    ManualOverridesRule = 2,
    /// <summary>今天有效的分配将在指定天数内到期。</summary>
    ExpiringSoon = 3,
    /// <summary>今天同时落在几条同档、指向不同考勤组的同类规则下，裁不出谁管他：不再给他新建这一类规则的分配，
    /// 冲突出现前已有的那条分配保留，直到 HR 处理。</summary>
    RuleConflict = 4
}

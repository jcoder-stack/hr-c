namespace JcStack.Attendance.Schedule;

public enum AssignmentSource
{
    Manual = 0,
    DepartmentRule = 1,
    DefaultGroup = 2,

    /// <summary>标签规则展开出来的分配。枚举值必须留在 DefaultGroup 之后——
    /// 优先级由 ScheduleGenerator.ResolveGroup 的判定顺序表达，不由枚举值大小表达。</summary>
    TagRule = 3,

    /// <summary>HR 月度花名册直接生成的分配，按月生效。优先级低于手工与企微规则，作为企微没有记录时的兜底。</summary>
    Roster = 4,

    /// <summary>按企微每天的所属规则经规则对应表生成的分配，由系统维护，HR 不能手工增删改。优先级仅次于手工。</summary>
    WeComRule = 5
}

public static class AssignmentSourceExtensions
{
    /// <summary>由部门规则或标签规则展开而来。这类行下次展开会被重新覆盖，手工改动留不住。</summary>
    public static bool IsRuleGenerated(this AssignmentSource source)
        => source is AssignmentSource.DepartmentRule or AssignmentSource.TagRule;

    /// <summary>花名册与企微规则：系统直接逐人生成，压过标签与部门规则，只有手工分配比它们高。</summary>
    public static bool IsPerEmployeeGenerated(this AssignmentSource source)
        => source is AssignmentSource.Roster or AssignmentSource.WeComRule;
}

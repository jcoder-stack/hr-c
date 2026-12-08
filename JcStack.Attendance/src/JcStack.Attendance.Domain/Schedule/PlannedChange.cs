using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Schedule;

/// <summary>对账计划里的一条变更：对哪个员工的哪条分配做什么、区间变成什么样、为什么。
/// <paramref name="AssignmentId"/> 为空表示新建；<paramref name="From"/> 与 <paramref name="To"/> 是变更之后的区间。</summary>
public sealed record PlannedChange(
    Guid EmployeeId,
    PlannedChangeKind Kind,
    Guid? AssignmentId,
    Guid? FromGroupId,
    Guid? ToGroupId,
    DateOnly From,
    DateOnly? To,
    ChangeReason Reason);

/// <summary>一名员工同时落在多条同类规则下、按优先级与上下级线都裁不出谁管他（同档、指向不同考勤组）。
/// 系统不替业务方择一：不给这个人新建这一类的分配，冲突出现前已有的那条保留，由使用者调整优先级、排除他或给他手工分配。</summary>
public sealed record RuleConflict(Guid EmployeeId, IReadOnlyList<Guid> RuleIds);

/// <summary>一条规则与现状的差异，执行前可原样展示给使用者确认。</summary>
public sealed record ExpansionPlan(Guid RuleId, IReadOnlyList<PlannedChange> Changes)
{
    public static readonly ExpansionPlan Empty = new(Guid.Empty, Array.Empty<PlannedChange>());

    /// <summary>被跳过的冲突员工。不是位置参数：绝大多数计划没有冲突，构造时不该逼每个调用方写一个空集合。</summary>
    public IReadOnlyList<RuleConflict> Conflicts { get; init; } = Array.Empty<RuleConflict>();

    /// <summary>新建的分配记成哪种来源，由规则的 target 决定。撤销类计划不新建，用不到它。</summary>
    public AssignmentSource Source { get; init; } = AssignmentSource.DepartmentRule;

    public int Created => Changes.Count(c => c.Kind == PlannedChangeKind.Create);
    public int Updated => Changes.Count(c => c.Kind == PlannedChangeKind.UpdateExpiry);
    /// <summary>删除的是尚未生效的分配，没有留下任何历史，不算在关闭数里。</summary>
    public int Closed => Changes.Count(c => c.Kind == PlannedChangeKind.Close);

    public IReadOnlyList<Guid> AffectedEmployeeIds => Changes.Select(c => c.EmployeeId).Distinct().ToList();

    /// <summary>新建分配里最早的生效日，可能早于今天（新人回填到入职日），重排要从这天算起。</summary>
    public DateOnly? EarliestEffectiveDate
        => Changes.Where(c => c.Kind == PlannedChangeKind.Create).Select(c => (DateOnly?)c.From).Min();
}

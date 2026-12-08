using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Schedule;

public enum ArbiterVerdict { ThisWins, Yield, SameGroup, Conflict }

/// <summary>一个员工被多条部门规则同时覆盖时的裁决结果：<paramref name="Winner"/> 为管他的那条；
/// 最高档里指向不同考勤组、又不在同一条上下级线上时没有胜者，<paramref name="Conflicting"/> 列出僵持的规则。</summary>
public sealed record DepartmentRuleResolution(AssignmentRule? Winner, IReadOnlyList<AssignmentRule> Conflicting)
{
    public bool IsConflicted => Conflicting.Count > 0;
}

/// <summary>同一员工被两条部门规则覆盖时谁管他：先比优先级，同档只在同一条上下级线上比具体，跨分支同档不同组即冲突。
/// 深浅只在同一条线上有意义，跨分支比深浅会得出一个没人设定过的结果。展开器、巡检与场景查询共用这一份口径。</summary>
public static class DepartmentRuleArbiter
{
    /// <param name="isStrictlyMoreSpecific">(a, b) → a 所挂部门是否在 b 所挂部门的子树内且不同于 b（同一条线上 a 更具体）</param>
    public static ArbiterVerdict Judge(AssignmentRule self, AssignmentRule other, Func<AssignmentRule, AssignmentRule, bool> isStrictlyMoreSpecific)
    {
        if (other.Priority > self.Priority) return ArbiterVerdict.Yield;
        if (other.Priority < self.Priority) return ArbiterVerdict.ThisWins;
        if (isStrictlyMoreSpecific(other, self)) return ArbiterVerdict.Yield;
        if (isStrictlyMoreSpecific(self, other)) return ArbiterVerdict.ThisWins;
        return other.AttendanceGroupId == self.AttendanceGroupId ? ArbiterVerdict.SameGroup : ArbiterVerdict.Conflict;
    }

    /// <summary>在覆盖同一员工的全部候选里裁出管他的那条。
    /// 同档同组的几条结果一样，只留 Id 最小的那条管人——两条都占会长出等价的重复分配，两条都让位又会让人掉出去，
    /// 取 Id 是为了每次对账都落在同一条上，不来回翻。</summary>
    public static DepartmentRuleResolution Resolve(IEnumerable<AssignmentRule> candidates, Func<AssignmentRule, AssignmentRule, bool> isStrictlyMoreSpecific)
    {
        var distinct = candidates.GroupBy(r => r.Id).Select(g => g.First()).ToList();
        var survivors = distinct
            .Where(self => !distinct.Any(other => other.Id != self.Id && Judge(self, other, isStrictlyMoreSpecific) == ArbiterVerdict.Yield))
            .OrderBy(r => r.Id)
            .ToList();

        return survivors.Select(r => r.AttendanceGroupId).Distinct().Count() > 1
            ? new DepartmentRuleResolution(null, survivors)
            : new DepartmentRuleResolution(survivors.FirstOrDefault(), Array.Empty<AssignmentRule>());
    }
}

using System;

namespace JcStack.Attendance.Policy;

/// <summary>一条规则对应登记在某一时刻的内容；新建前、删除后用 null 表示。</summary>
public readonly record struct RuleMappingState(Guid? AttendanceGroupId, DateOnly EffectiveFrom, DateOnly? EffectiveTo)
{
    public static RuleMappingState Of(RuleGroupMapping mapping) => new(mapping.AttendanceGroupId, mapping.EffectiveFrom, mapping.EffectiveTo);

    public DateOnly To => EffectiveTo ?? DateOnly.MaxValue;
}

/// <summary>改一条规则对应后，哪些日子的企微规则分配要重新生成、哪些日子要重算。</summary>
public static class RuleMappingImpact
{
    /// <summary>
    /// 改前、改后两个区间合起来的日子解析结果都可能变；封账日子的分配与结果已定格，从最后一个封账日次日起算。
    /// 登记没变或区间全在封账里时返回 null，什么都不用做。
    /// </summary>
    public static (DateOnly From, DateOnly To)? RegenerationRange(RuleMappingState? before, RuleMappingState? after, DateOnly? lastClosed)
    {
        if (before == after || (before ?? after) is not { } any) return null;
        var from = Min(before?.EffectiveFrom ?? any.EffectiveFrom, after?.EffectiveFrom ?? any.EffectiveFrom);
        var to = Max(before?.To ?? any.To, after?.To ?? any.To);
        if (lastClosed is { } closed && closed >= from)
        {
            if (closed >= to) return null;
            from = closed.AddDays(1);
        }
        return (from, to);
    }

    /// <summary>
    /// 按对应表全员重建：从最早的规则段起都可能与现有分配不一致，封账日子已定格，从最后一个封账日次日起算；
    /// 最后一段向后延续，所以一直到最后。
    /// </summary>
    public static (DateOnly From, DateOnly To) RebuildRange(DateOnly firstSpanDay, DateOnly? lastClosed)
        => (lastClosed is { } closed && closed >= firstSpanDay ? closed.AddDays(1) : firstSpanDay, DateOnly.MaxValue);

    /// <summary>重算只到有变化的人最后一次企微观测为止：之后的日子还没有打卡数据，排班已随分配重新生成重排。</summary>
    public static (DateOnly From, DateOnly To)? RecalculationRange((DateOnly From, DateOnly To) regeneration, DateOnly lastObserved)
    {
        var to = Min(regeneration.To, lastObserved);
        return to < regeneration.From ? null : (regeneration.From, to);
    }

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
}

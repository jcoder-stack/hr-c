using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Policy;

/// <summary>维护规则对应表：同一个名字同一天只能有一条有效登记，已封账日子的对应结果不能被改动。</summary>
public class RuleGroupMappingManager : DomainService
{
    private readonly IRuleGroupMappingRepository _mappings;
    private readonly IClosedPeriodGuard _closedPeriods;

    public RuleGroupMappingManager(IRuleGroupMappingRepository mappings, IClosedPeriodGuard closedPeriods)
    {
        _mappings = mappings;
        _closedPeriods = closedPeriods;
    }

    /// <summary>建一条登记并完成校验；不落库，由调用方插入。</summary>
    public virtual async Task<RuleGroupMapping> CreateAsync(string name, Guid? attendanceGroupId, DateOnly effectiveFrom, DateOnly? effectiveTo)
    {
        var mapping = new RuleGroupMapping(GuidGenerator.Create(), CurrentTenant.Id, name, attendanceGroupId, effectiveFrom, effectiveTo);
        await _closedPeriods.ThrowIfIntersectsAsync(effectiveFrom, effectiveTo ?? DateOnly.MaxValue);
        await EnsureNoOverlapAsync(mapping);
        return mapping;
    }

    /// <summary>
    /// 改组时新旧两个区间的每一天结果都会变，都不能碰封账；只改区间时只有两个区间不重合的那几天结果会变，
    /// 所以一条从已封账月份起、一直有效的登记仍可以在未封账的日子上结束。
    /// </summary>
    public virtual async Task UpdateAsync(RuleGroupMapping mapping, Guid? attendanceGroupId, DateOnly effectiveFrom, DateOnly? effectiveTo)
    {
        var (oldFrom, oldTo) = (mapping.EffectiveFrom, mapping.EffectiveTo ?? DateOnly.MaxValue);
        var groupChanged = mapping.AttendanceGroupId != attendanceGroupId;

        mapping.SetGroup(attendanceGroupId).SetPeriod(effectiveFrom, effectiveTo);
        var (newFrom, newTo) = (mapping.EffectiveFrom, mapping.EffectiveTo ?? DateOnly.MaxValue);

        var changed = groupChanged
            ? new List<(DateOnly From, DateOnly To)> { (oldFrom, oldTo), (newFrom, newTo) }
            : SymmetricDifference(oldFrom, oldTo, newFrom, newTo);
        foreach (var (from, to) in changed)
            await _closedPeriods.ThrowIfIntersectsAsync(from, to);

        await EnsureNoOverlapAsync(mapping);
    }

    public virtual async Task DeleteAsync(RuleGroupMapping mapping)
    {
        await _closedPeriods.ThrowIfIntersectsAsync(mapping.EffectiveFrom, mapping.EffectiveTo ?? DateOnly.MaxValue);
        await _mappings.DeleteAsync(mapping);
    }

    private async Task EnsureNoOverlapAsync(RuleGroupMapping mapping)
    {
        var sameKey = await _mappings.GetListByNameKeyAsync(mapping.NameKey);
        var clash = sameKey.FirstOrDefault(other => other.Id != mapping.Id && other.SameNameAs(mapping) && other.Overlaps(mapping.EffectiveFrom, mapping.EffectiveTo));
        if (clash == null) return;
        // 一直有效的登记没有失效日，单独一句话说「起一直有效」，免得文案里留一个空的结束日
        throw clash.EffectiveTo is { } to
            ? new BusinessException(AttendanceErrorCodes.RuleMappingOverlap)
                .WithData("Name", mapping.Name).WithData("EffectiveFrom", clash.EffectiveFrom).WithData("EffectiveTo", to)
            : new BusinessException(AttendanceErrorCodes.RuleMappingOverlapOpenEnded)
                .WithData("Name", mapping.Name).WithData("EffectiveFrom", clash.EffectiveFrom);
    }

    private static List<(DateOnly From, DateOnly To)> SymmetricDifference(DateOnly from1, DateOnly to1, DateOnly from2, DateOnly to2)
    {
        if (to1 < from2 || to2 < from1) return new() { (from1, to1), (from2, to2) };
        var segments = new List<(DateOnly, DateOnly)>();
        if (from1 != from2) segments.Add(from1 < from2 ? (from1, from2.AddDays(-1)) : (from2, from1.AddDays(-1)));
        if (to1 != to2) segments.Add(to1 < to2 ? (to1.AddDays(1), to2) : (to2.AddDays(1), to1));
        return segments;
    }
}

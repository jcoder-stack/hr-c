using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Policy;

/// <summary>按生效日修正、新增、删除考勤组与班次的规则版本。
/// 生效日等于已有某版的生效日就是修正这一版（改它覆盖的所有日子），否则从该日起新增一版；
/// 生效日为空指没有生效日的那一版：只有这一版时直接可用；已分版本时调用方必须同时声明 undated，免得漏传日期把最早一版整段改掉。
/// 返回的区间是规则因此变了的日子，调用方据此算影响面、重算；今天起的排班在这里直接标记重排。</summary>
public class PolicyVersionManager : DomainService
{
    private readonly IClosedPeriodGuard _closedPeriods;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IEmployeeDayScheduleRepository _schedules;

    public PolicyVersionManager(IClosedPeriodGuard closedPeriods, ITenantTimeZoneProvider tenantTimeZone, IEmployeeDayScheduleRepository schedules)
    {
        _closedPeriods = closedPeriods;
        _tenantTimeZone = tenantTimeZone;
        _schedules = schedules;
    }

    public virtual async Task<(DateOnly From, DateOnly? To)> SaveGroupRulesAsync(AttendanceGroup group, DateOnly? effectiveFrom, AttendanceGroupRules rules, bool undated = false)
    {
        Check.NotNull(rules, nameof(rules));
        var updated = Upsert(group.Timeline(), effectiveFrom, rules, undated);
        var range = await GuardAsync(updated.Select(e => e.From).ToList(), effectiveFrom, UsedByGroup(group.Id));
        await ReplaceGroupTimelineAsync(group, updated, range);
        return range;
    }

    public virtual async Task<(DateOnly From, DateOnly? To)> DeleteGroupVersionAsync(AttendanceGroup group, DateOnly? effectiveFrom, bool undated = false)
    {
        var timeline = group.Timeline();
        var range = await GuardDeleteAsync(timeline.Select(e => e.From).ToList(), effectiveFrom, undated, typeof(AttendanceGroupVersion), UsedByGroup(group.Id));
        await ReplaceGroupTimelineAsync(group, timeline.Where(e => e.From != effectiveFrom).ToList(), range);
        return range;
    }

    /// <param name="standardWorkdayMinutes">租户的标准工作日分钟数，休息时段合理性检查用；领域层不读设置，由调用方取好传入。</param>
    public virtual async Task<(DateOnly From, DateOnly? To)> SaveShiftRulesAsync(Shift shift, DateOnly? effectiveFrom, ShiftRules rules, int standardWorkdayMinutes, bool undated = false)
    {
        Check.NotNull(rules, nameof(rules));
        // 休息时段检查对被保存的这一版做，不论它是不是班次上的那一版
        shift.Preview(rules).ValidateRestPeriod(standardWorkdayMinutes);
        var updated = Upsert(shift.Timeline(), effectiveFrom, rules, undated);
        var range = await GuardAsync(updated.Select(e => e.From).ToList(), effectiveFrom, UsedByShift(shift.Id));
        await ReplaceShiftTimelineAsync(shift, updated, range);
        return range;
    }

    public virtual async Task<(DateOnly From, DateOnly? To)> DeleteShiftVersionAsync(Shift shift, DateOnly? effectiveFrom, bool undated = false)
    {
        var timeline = shift.Timeline();
        var range = await GuardDeleteAsync(timeline.Select(e => e.From).ToList(), effectiveFrom, undated, typeof(ShiftVersion), UsedByShift(shift.Id));
        await ReplaceShiftTimelineAsync(shift, timeline.Where(e => e.From != effectiveFrom).ToList(), range);
        return range;
    }

    /// <summary>区间内只有一版前后规则（区间就是一版覆盖的日子），排班相关的规则变了才重排。
    /// 组上最新一版的模式、匹配、日历一变，组自己已标记今天起全部重排，不再重复。</summary>
    private async Task ReplaceGroupTimelineAsync(AttendanceGroup group, List<(DateOnly? From, AttendanceGroupRules Rules)> timeline, (DateOnly From, DateOnly? To) range)
    {
        var before = group.Timeline();
        group.ReplaceTimeline(timeline);
        var after = group.Timeline();
        var rootRescheduled = !before[^1].Rules.SameSchedule(after[^1].Rules);
        if (!rootRescheduled && !RulesOn(before, range.From).SameSchedule(RulesOn(after, range.From)))
            group.InvalidateSchedulesOn(await FutureDatesAsync(range));
    }

    /// <inheritdoc cref="ReplaceGroupTimelineAsync"/>
    private async Task ReplaceShiftTimelineAsync(Shift shift, List<(DateOnly? From, ShiftRules Rules)> timeline, (DateOnly From, DateOnly? To) range)
    {
        var before = shift.Timeline();
        shift.ReplaceTimeline(timeline);
        if (!RulesOn(before, range.From).SameSchedule(RulesOn(shift.Timeline(), range.From)))
            shift.InvalidateSchedulesOn(await FutureDatesAsync(range));
    }

    /// <summary>某天在用的那一版；早于所有版本的日子用最早一版，与按日期取版本一致。</summary>
    private static T RulesOn<T>(IReadOnlyList<(DateOnly? From, T Rules)> timeline, DateOnly date)
        => timeline.LastOrDefault(e => (e.From ?? DateOnly.MinValue) <= date, timeline[0]).Rules;

    /// <summary>按这个生效日保存会改动哪些日子，不做任何修改；保存前给影响面用。</summary>
    public virtual (DateOnly From, DateOnly? To) RangeOfSave(AttendanceGroup group, DateOnly? effectiveFrom, bool undated = false)
        => RangeOfSave(group.Timeline().Select(e => e.From).ToList(), effectiveFrom, undated);

    /// <inheritdoc cref="RangeOfSave(AttendanceGroup, DateOnly?, bool)"/>
    public virtual (DateOnly From, DateOnly? To) RangeOfSave(Shift shift, DateOnly? effectiveFrom, bool undated = false)
        => RangeOfSave(shift.Timeline().Select(e => e.From).ToList(), effectiveFrom, undated);

    private static (DateOnly From, DateOnly? To) RangeOfSave(List<DateOnly?> starts, DateOnly? effectiveFrom, bool undated)
    {
        EnsureVersionDateGiven(starts, effectiveFrom, undated);
        if (!starts.Contains(effectiveFrom)) starts = starts.Append(effectiveFrom).OrderBy(d => d.HasValue).ThenBy(d => d).ToList();
        return Coverage(starts, starts.IndexOf(effectiveFrom));
    }

    private static List<(DateOnly? From, T Rules)> Upsert<T>(IReadOnlyList<(DateOnly? From, T Rules)> timeline, DateOnly? effectiveFrom, T rules, bool undated)
    {
        EnsureVersionDateGiven(timeline.Select(e => e.From).ToList(), effectiveFrom, undated);
        return timeline.Where(e => e.From != effectiveFrom).Append((From: effectiveFrom, Rules: rules))
            .OrderBy(e => e.From.HasValue).ThenBy(e => e.From).ToList();
    }

    /// <summary>生效日为空指没有生效日的那一版。只有这一版时不会指错；已分版本时空值也可能是漏传了日期，
    /// 所以要 <paramref name="undated"/> 明说「就是指没有生效日的那一版」，并且这一版确实存在。给了生效日时 undated 不起作用。</summary>
    public static void EnsureVersionDateGiven(IReadOnlyList<DateOnly?> starts, DateOnly? effectiveFrom, bool undated = false)
    {
        if (effectiveFrom != null) return;
        if (starts.Count == 1 && starts[0] == null) return;
        if (undated && starts.Contains(null)) return;
        throw new BusinessException(AttendanceErrorCodes.PolicyVersionDateRequired);
    }

    private Func<IReadOnlyList<ClosedRange>, Task<bool>> UsedByGroup(Guid groupId) => ranges => _schedules.AnyByGroupWithinAsync(groupId, ranges);
    private Func<IReadOnlyList<ClosedRange>, Task<bool>> UsedByShift(Guid shiftId) => ranges => _schedules.AnyByShiftWithinAsync(shiftId, ranges);

    /// <summary>带生效日的版本：它覆盖的日子碰到已封账周期就拒绝（最早一版生效日之前不在版本管辖内）。
    /// 没有生效日的版本兜着之前的所有日子，但上线后新建的组或班次在早先的已封账月份里根本没被用过，改它不影响任何定格的结果；
    /// 所以只拦已封账周期里确实排过它的日子——建好后补分配到某月、那个月随后封账，同样会被拦住。</summary>
    private async Task<(DateOnly From, DateOnly? To)> GuardAsync(List<DateOnly?> starts, DateOnly? effectiveFrom, Func<IReadOnlyList<ClosedRange>, Task<bool>> usedIn)
    {
        var index = starts.IndexOf(effectiveFrom);
        var coverage = Coverage(starts, index);
        var end = coverage.To ?? DateOnly.MaxValue;
        if (starts[index] is { } start)
        {
            await EnsureNotClosedAsync(start, end);
            return coverage;
        }
        foreach (var closed in (await _closedPeriods.GetClosedRangesAsync(DateOnly.MinValue, end)).OrderBy(r => r.From))
            if (await usedIn(new[] { closed }))
                throw new BusinessException(AttendanceErrorCodes.PolicyVersionClosed).WithData("Code", closed.Code);
        return coverage;
    }

    private async Task<(DateOnly From, DateOnly? To)> GuardDeleteAsync(List<DateOnly?> starts, DateOnly? effectiveFrom, bool undated, Type versionType, Func<IReadOnlyList<ClosedRange>, Task<bool>> usedIn)
    {
        EnsureVersionDateGiven(starts, effectiveFrom, undated);
        var index = starts.IndexOf(effectiveFrom);
        if (index < 0) throw new EntityNotFoundException(versionType, effectiveFrom?.ToString("yyyy-MM-dd") ?? "(null)");
        if (starts.Count == 1) throw new BusinessException(AttendanceErrorCodes.PolicyVersionLast);
        return await GuardAsync(starts, effectiveFrom, usedIn);
    }

    /// <summary>第 index 版改动的日子：从它的生效日到下一版生效日前一天。最早一版还兜着它之前的所有日子（按日期取版本时早于所有版本的日子用最早一版），所以从最小日期起。</summary>
    private static (DateOnly From, DateOnly? To) Coverage(List<DateOnly?> starts, int index)
    {
        var from = index == 0 ? DateOnly.MinValue : starts[index]!.Value;
        DateOnly? to = index + 1 < starts.Count ? starts[index + 1]!.Value.AddDays(-1) : null;
        return (from, to);
    }

    private async Task EnsureNotClosedAsync(DateOnly from, DateOnly end)
    {
        if (from > end) return;
        var hit = (await _closedPeriods.GetClosedRangesAsync(from, end)).FirstIntersecting(from, end);
        if (hit != null) throw new BusinessException(AttendanceErrorCodes.PolicyVersionClosed).WithData("Code", hit.Code);
    }

    /// <summary>区间里今天及以后的日子：已生成的排班要按新版本重排。过去的日子随重算重排，这里不管；
    /// 远于单次生成上限的日子还没有排班，等地平线滚到那里自然按新版本生成。</summary>
    private async Task<IReadOnlyList<DateOnly>> FutureDatesAsync((DateOnly From, DateOnly? To) range)
    {
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var cap = today.AddDays(AttendanceConsts.MaxScheduleRangeDays);
        var from = range.From > today ? range.From : today;
        var to = range.To is { } t && t < cap ? t : cap;
        if (from > to) return Array.Empty<DateOnly>();
        return Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays).ToList();
    }
}

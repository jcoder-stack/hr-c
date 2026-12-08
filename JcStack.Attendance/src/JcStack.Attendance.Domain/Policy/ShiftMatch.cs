using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Values;

namespace JcStack.Attendance.Policy;

/// <summary>候选班次及其匹配时段；时段为相对当天零点的偏移，左闭右开，可超过 24 小时表示跨零点。</summary>
public sealed record ShiftMatchCandidate(Guid ShiftId, TimeSpan WindowStart, TimeSpan WindowEnd);

/// <summary>按首次上班打卡时刻在候选班次中挑选当天班次的配置。时段之间允许留空档，落在空档的打卡不匹配任何候选。</summary>
public sealed class ShiftMatch : ValueObject
{
    private static readonly TimeSpan MaxOffset = TimeSpan.FromHours(48);
    private static readonly TimeSpan MaxSpan = TimeSpan.FromHours(24);

    public IReadOnlyList<ShiftMatchCandidate> Candidates { get; }

    /// <summary>所有候选时段的最早起点。</summary>
    public TimeSpan RangeStart => Candidates[0].WindowStart;

    /// <summary>所有候选时段的最晚终点。</summary>
    public TimeSpan RangeEnd => Candidates[^1].WindowEnd;

    private ShiftMatch(IReadOnlyList<ShiftMatchCandidate> candidates) => Candidates = candidates;

    public static ShiftMatch Create(IEnumerable<ShiftMatchCandidate> candidates)
    {
        var list = Check.NotNull(candidates, nameof(candidates)).OrderBy(c => c.WindowStart).ToArray();
        if (list.Length < 2) throw Invalid("CandidatesTooFew");
        if (list.Select(c => c.ShiftId).Distinct().Count() != list.Length) throw Invalid("DuplicateShift");
        if (list.Any(c => c.WindowStart < TimeSpan.Zero || c.WindowStart >= c.WindowEnd || c.WindowEnd > MaxOffset)) throw Invalid("WindowInvalid");
        for (var i = 1; i < list.Length; i++)
            if (list[i].WindowStart < list[i - 1].WindowEnd) throw Invalid("WindowOverlap");
        // 首尾跨度超过一天，同一个打卡时刻在相邻两天会各命中一个候选
        if (list[^1].WindowEnd - list[0].WindowStart > MaxSpan) throw Invalid("SpanTooLong");
        return new ShiftMatch(list);
    }

    /// <summary>打卡时刻（相对当天零点的偏移）落在哪个候选时段；落在空档或范围外为 null。</summary>
    public ShiftMatchCandidate? CandidateAt(TimeSpan offsetFromDayStart)
        => Candidates.FirstOrDefault(c => offsetFromDayStart >= c.WindowStart && offsetFromDayStart < c.WindowEnd);

    private static BusinessException Invalid(string reason)
        => new BusinessException(AttendanceErrorCodes.ShiftMatchInvalid).WithData("Reason", reason);

    protected override IEnumerable<object> GetAtomicValues()
    {
        foreach (var c in Candidates.OrderBy(c => c.ShiftId))
        {
            yield return c.ShiftId; yield return c.WindowStart; yield return c.WindowEnd;
        }
    }

    public override bool Equals(object? obj) => obj != null && ValueEquals(obj);

    public override int GetHashCode()
        => GetAtomicValues().Aggregate(17, (hash, value) => unchecked(hash * 23 + (value?.GetHashCode() ?? 0)));
}

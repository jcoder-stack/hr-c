using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Policy;

/// <summary>班次某一版的规则快照：随版本变化的字段全在这里，编码留在班次上。</summary>
public sealed record ShiftRules(
    string Name,
    ShiftType Type,
    IReadOnlyList<CheckInSegment> Segments,
    int LateToleranceMinutes,
    int EarlyLeaveToleranceMinutes,
    int? RequiredPunchCount,
    TimeSpan? FlexInStart,
    TimeSpan? FlexInEnd,
    int? WorkDurationMinutes,
    TimeSpan? LunchStart,
    TimeSpan? LunchEnd,
    TimeSpan? OvertimeStartTime,
    TimeSpan? PunchWindowStart,
    TimeSpan? PunchWindowEnd)
{
    /// <summary>班内休息段，按开始时刻升序；没有这一项的旧快照即没有班内休息。</summary>
    public IReadOnlyList<ShiftRestBreak> RestBreaks { get; init; } = Array.Empty<ShiftRestBreak>();

    // 记录默认按引用比较班段列表，CheckInSegment 也只提供 ValueEquals；不改写的话两份内容相同的快照会被判为不同版本
    public bool Equals(ShiftRules? other)
        => other is not null
           && Name == other.Name && Type == other.Type && Segments.Count == other.Segments.Count && Segments.Zip(other.Segments).All(p => p.First.ValueEquals(p.Second))
           && LateToleranceMinutes == other.LateToleranceMinutes && EarlyLeaveToleranceMinutes == other.EarlyLeaveToleranceMinutes
           && RequiredPunchCount == other.RequiredPunchCount && FlexInStart == other.FlexInStart && FlexInEnd == other.FlexInEnd
           && WorkDurationMinutes == other.WorkDurationMinutes && LunchStart == other.LunchStart && LunchEnd == other.LunchEnd
           && RestBreaks.SequenceEqual(other.RestBreaks) && OvertimeStartTime == other.OvertimeStartTime && PunchWindowStart == other.PunchWindowStart && PunchWindowEnd == other.PunchWindowEnd;

    /// <summary>两版生成的排班窗口是否相同：名称、容忍分钟、加班起算只影响核算，不影响排班行。</summary>
    public bool SameSchedule(ShiftRules other)
        => Type == other.Type
           && Segments.Count == other.Segments.Count && Segments.Zip(other.Segments).All(p => p.First.Index == p.Second.Index && p.First.Start == p.Second.Start && p.First.End == p.Second.End)
           && RequiredPunchCount == other.RequiredPunchCount && FlexInStart == other.FlexInStart && FlexInEnd == other.FlexInEnd
           && WorkDurationMinutes == other.WorkDurationMinutes && LunchStart == other.LunchStart && LunchEnd == other.LunchEnd
           && RestBreaks.SequenceEqual(other.RestBreaks) && PunchWindowStart == other.PunchWindowStart && PunchWindowEnd == other.PunchWindowEnd;

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name); hash.Add(Type);
        foreach (var s in Segments) { hash.Add(s.Index); hash.Add(s.Start); hash.Add(s.End); }
        hash.Add(LateToleranceMinutes); hash.Add(EarlyLeaveToleranceMinutes); hash.Add(RequiredPunchCount);
        hash.Add(FlexInStart); hash.Add(FlexInEnd); hash.Add(WorkDurationMinutes); hash.Add(LunchStart); hash.Add(LunchEnd);
        foreach (var b in RestBreaks) hash.Add(b);
        hash.Add(OvertimeStartTime); hash.Add(PunchWindowStart); hash.Add(PunchWindowEnd);
        return hash.ToHashCode();
    }
}

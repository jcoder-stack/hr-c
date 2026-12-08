using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Values;

namespace JcStack.Attendance.Policy;

/// <summary>哪天上班、哪天休息、上班那天用哪个班次。周排与大小周用「休息日集合 + 一个班次」表达；循环排班按天序列表达；轮换按周在序列的班次之间切换。</summary>
public class WorkPattern : ValueObject
{
    public WorkPatternType Type { get; private set; }
    /// <summary>上班日用的班次；循环模式为空，班次在 Sequence 里逐日给出。</summary>
    public Guid? ShiftId { get; private set; }
    public IReadOnlyList<DayOfWeek> RestDays { get; private set; } = Array.Empty<DayOfWeek>();
    public IReadOnlyList<DayOfWeek> AltRestDays { get; private set; } = Array.Empty<DayOfWeek>();
    public IReadOnlyList<Guid?> Sequence { get; private set; } = Array.Empty<Guid?>();
    public DateOnly? AnchorDate { get; private set; }
    /// <summary>轮换模式每几周换到下一个班次；其它模式为空。</summary>
    public int? RotationWeeks { get; private set; }

    protected WorkPattern() { }

    public static WorkPattern Weekly(Guid shiftId, IReadOnlyCollection<DayOfWeek> restDays)
        => new() { Type = WorkPatternType.Weekly, ShiftId = shiftId, RestDays = NormalizeRestDays(restDays) };

    /// <summary>基准周一所在周用 restDays，之后逐周与 altRestDays 交替；基准之前的周按同一规律倒推。</summary>
    public static WorkPattern AlternatingWeekly(Guid shiftId, IReadOnlyCollection<DayOfWeek> restDays, IReadOnlyCollection<DayOfWeek> altRestDays, DateOnly anchorMonday)
    {
        if (anchorMonday.DayOfWeek != DayOfWeek.Monday)
            throw new BusinessException(AttendanceErrorCodes.WorkPatternInvalid).WithData("Reason", "AnchorNotMonday");
        return new WorkPattern
        {
            Type = WorkPatternType.AlternatingWeekly, ShiftId = shiftId,
            RestDays = NormalizeRestDays(restDays), AltRestDays = NormalizeRestDays(altRestDays), AnchorDate = anchorMonday
        };
    }

    public static WorkPattern Cycle(IReadOnlyList<Guid?> sequence, DateOnly anchor)
    {
        if (sequence.Count < AttendanceConsts.MinCycleLength || sequence.Count > AttendanceConsts.MaxCycleLength || sequence.All(x => x == null))
            throw new BusinessException(AttendanceErrorCodes.WorkPatternInvalid).WithData("Reason", "CycleInvalid");
        return new WorkPattern { Type = WorkPatternType.Cycle, Sequence = sequence.ToArray(), AnchorDate = anchor };
    }

    /// <summary>shifts 是轮换顺序（白、晚…），每 rotationWeeks 周切到下一个；锚点必须是周一，锚点之前按同一规律倒推。</summary>
    public static WorkPattern Rotation(IReadOnlyList<Guid> shifts, IReadOnlyCollection<DayOfWeek> restDays, int rotationWeeks, DateOnly anchorMonday)
    {
        if (shifts.Count < 2 || shifts.Count > AttendanceConsts.MaxCycleLength || shifts.Distinct().Count() != shifts.Count)
            throw new BusinessException(AttendanceErrorCodes.WorkPatternInvalid).WithData("Reason", "RotationShiftsInvalid");
        if (rotationWeeks < 1 || rotationWeeks > AttendanceConsts.MaxRotationWeeks)
            throw new BusinessException(AttendanceErrorCodes.WorkPatternInvalid).WithData("Reason", "RotationWeeksInvalid");
        if (anchorMonday.DayOfWeek != DayOfWeek.Monday)
            throw new BusinessException(AttendanceErrorCodes.WorkPatternInvalid).WithData("Reason", "AnchorNotMonday");
        return new WorkPattern
        {
            Type = WorkPatternType.Rotation, Sequence = shifts.Cast<Guid?>().ToArray(),
            RestDays = NormalizeRestDays(restDays), RotationWeeks = rotationWeeks, AnchorDate = anchorMonday
        };
    }

    private static DayOfWeek[] NormalizeRestDays(IReadOnlyCollection<DayOfWeek> restDays)
    {
        var days = restDays.Distinct().OrderBy(d => d).ToArray();
        if (days.Length == 7 || days.Any(d => !Enum.IsDefined(d)))
            throw new BusinessException(AttendanceErrorCodes.WorkPatternInvalid).WithData("Reason", "RestDaysInvalid");
        return days;
    }

    /// <summary>anchorOverride 用于按分配覆盖基准日，让同组的人错开相位；Weekly 没有相位概念，忽略该参数。</summary>
    public Guid? ShiftIdOn(DateOnly date, DateOnly? anchorOverride = null)
    {
        switch (Type)
        {
            case WorkPatternType.Weekly:
                return RestDays.Contains(date.DayOfWeek) ? null : ShiftId;
            case WorkPatternType.AlternatingWeekly:
            {
                // 相位以周为单位：基准不落在周一时，整周数相除在基准两侧不对称，交替会在基准处断掉；一律归一到基准所在周的周一
                var anchor = MondayOf(anchorOverride ?? AnchorDate!.Value);
                var weeks = (MondayOf(date).DayNumber - anchor.DayNumber) / 7;
                var parity = ((weeks % 2) + 2) % 2;
                return (parity == 0 ? RestDays : AltRestDays).Contains(date.DayOfWeek) ? null : ShiftId;
            }
            case WorkPatternType.Rotation:
                return RestDays.Contains(date.DayOfWeek) ? null : RotationShiftOn(date, anchorOverride);
            default:
            {
                var anchor = anchorOverride ?? AnchorDate!.Value;
                var offset = date.DayNumber - anchor.DayNumber;
                var idx = ((offset % Sequence.Count) + Sequence.Count) % Sequence.Count;
                return Sequence[idx];
            }
        }
    }

    /// <summary>若这天是工作日该用哪个班次——给日历补班日用：轮换取当块班次而不是序列首项，否则乙组在晚班块里碰上补班日会被排成白班。</summary>
    public Guid? WorkdayShiftIdOn(DateOnly date, DateOnly? anchorOverride = null)
        => Type switch
        {
            WorkPatternType.Weekly or WorkPatternType.AlternatingWeekly => ShiftId,
            WorkPatternType.Rotation => RotationShiftOn(date, anchorOverride),
            _ => ShiftIdOn(date, anchorOverride) ?? DefaultShiftId
        };

    /// <summary>循环模式的兜底班次：序列里第一个非空项。</summary>
    public Guid? DefaultShiftId => ShiftId ?? Sequence.FirstOrDefault(x => x.HasValue);

    public IReadOnlySet<Guid> ReferencedShiftIds
        => (ShiftId.HasValue ? new[] { ShiftId.Value } : Enumerable.Empty<Guid>())
            .Concat(Sequence.Where(x => x.HasValue).Select(x => x!.Value)).ToHashSet();

    private static DateOnly MondayOf(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    /// <summary>轮换里这一天所在「块」的班次，不看休息日；补班日也用它。</summary>
    private Guid? RotationShiftOn(DateOnly date, DateOnly? anchorOverride)
    {
        var anchor = MondayOf(anchorOverride ?? AnchorDate!.Value);
        var weeks = (MondayOf(date).DayNumber - anchor.DayNumber) / 7;
        // 锚点之前的周数为负，要向下取整才能与锚点之后对称地倒推
        var block = (int)Math.Floor(weeks / (double)RotationWeeks!.Value);
        var idx = ((block % Sequence.Count) + Sequence.Count) % Sequence.Count;
        return Sequence[idx];
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Type; yield return ShiftId ?? Guid.Empty; yield return AnchorDate ?? default; yield return RotationWeeks ?? 0;
        // 先给出各列表长度，避免两套休息日拼接后无法区分归属
        yield return RestDays.Count; foreach (var d in RestDays) yield return d;
        yield return AltRestDays.Count; foreach (var d in AltRestDays) yield return d;
        yield return Sequence.Count; foreach (var x in Sequence) yield return x ?? Guid.Empty;
    }

    // ValueObject 基类只提供 ValueEquals，未覆写 Equals/GetHashCode；这里补上以获得结构相等语义
    public override bool Equals(object? obj) => obj != null && ValueEquals(obj);

    public override int GetHashCode()
        => GetAtomicValues().Aggregate(17, (hash, value) => unchecked(hash * 23 + (value?.GetHashCode() ?? 0)));
}

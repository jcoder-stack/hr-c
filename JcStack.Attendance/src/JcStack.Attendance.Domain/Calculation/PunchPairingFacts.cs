using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Calculation;

/// <summary>判班次与打卡不符要用的配对事实。<paramref name="StrayPunchIds"/> 是游离卡：按实际打卡没配上对的卡。
/// 企微失效卡不因失效本身算游离：整晚夜班的卡都可能被标失效，它们照样配得上对。
/// <paramref name="CheckInOfCheckOut"/> 是每张配上对的下班卡对应的上班卡。</summary>
public sealed record PunchPairingFacts(IReadOnlySet<Guid> StrayPunchIds, IReadOnlyDictionary<Guid, Guid> CheckInOfCheckOut)
{
    public static readonly PunchPairingFacts None = new(new HashSet<Guid>(), new Dictionary<Guid, Guid>());

    /// <summary>排班行转成配对要用的一天：归属窗口换成本地，自由打卡班按班次类型判。</summary>
    public static PairingDay DayOf(EmployeeDaySchedule schedule, Shift? shift, TimeZoneInfo tz)
        => new(schedule.Date, LocalTime.ToLocal(schedule.WindowStartUtc, tz), LocalTime.ToLocal(schedule.WindowEndUtc, tz),
            schedule.Kind == DayKind.ScheduledWorkday, null, false,
            schedule.Kind == DayKind.ScheduledWorkday && shift?.AsOf(schedule.Date).Type == ShiftType.Free);

    /// <summary>配对前就要剔掉的卡：HR 作废、补卡超期、补卡未通过。核算与「没排班有打卡」共用，两边对同一批卡配出同一结果。</summary>
    public static Func<PunchRecord, bool> Dropper(IReadOnlySet<Guid> voided, IReadOnlySet<Guid> expiredMakeups, MakeupMinutes makeupMinutes)
        => p => voided.Contains(p.Id) || expiredMakeups.Contains(p.Id) || MakeupMinutes.DropsAsUnapproved(makeupMinutes.Unapproved, p);

    /// <param name="punches">要覆盖被核算各天前后各一天的卡：跨零点的卡对会跨出核算范围，只取核算范围的卡会把它切断，两头都成了游离卡。</param>
    /// <param name="days">这些卡所在各天的排班与班次，给出归属窗口与是否自由打卡。</param>
    /// <param name="makeupSides">补卡生成的卡的补卡类型；其余卡取企微打卡类型。</param>
    /// <param name="dropped">核算前就剔掉的卡（见 <see cref="Dropper"/>），不参与配对。</param>
    public static PunchPairingFacts Resolve(IReadOnlyList<PunchRecord> punches, IReadOnlyList<(EmployeeDaySchedule Schedule, Shift? Shift)> days,
        IReadOnlyDictionary<Guid, PunchType> makeupSides, Func<PunchRecord, bool> dropped, TimeZoneInfo tz)
    {
        // 核算没有周期边界，取卡时已前后各放一天：开头那张前面没有上班卡的下班卡照常记没配上对
        var paired = Pair(punches, days, makeupSides, dropped, tz, DateOnly.MinValue);
        var strays = paired.Unpaired.Select(p => Guid.Parse(p.Key)).ToHashSet();
        var checkInOf = paired.Pairs.ToDictionary(p => Guid.Parse(p.Out.Key), p => Guid.Parse(p.In.Key));
        return new PunchPairingFacts(strays, checkInOf);
    }

    /// <summary>按实际打卡配对；校准取代按各天窗口判，与核算同一口径。<paramref name="periodFrom"/> 见 <see cref="ActualShiftPairing.PairPunches"/>。</summary>
    public static PairingResult Pair(IReadOnlyList<PunchRecord> punches, IReadOnlyList<(EmployeeDaySchedule Schedule, Shift? Shift)> days,
        IReadOnlyDictionary<Guid, PunchType> makeupSides, Func<PunchRecord, bool> dropped, TimeZoneInfo tz, DateOnly periodFrom)
    {
        var (pairingPunches, pairingDays) = Inputs(punches, days, makeupSides, dropped, tz);
        return ActualShiftPairing.PairPunches(pairingPunches, pairingDays, periodFrom);
    }

    /// <summary>与 <see cref="Pair"/> 同一批输入，再按排班贴日 / 夜标签。<paramref name="dayFacts"/> 给出某天排的班是否跨零点（不知道为 null）与后端有没有判班次与打卡不符。</summary>
    public static IReadOnlyDictionary<DateOnly, ActualShift> Shifts(IReadOnlyList<PunchRecord> punches, IReadOnlyList<(EmployeeDaySchedule Schedule, Shift? Shift)> days,
        IReadOnlyDictionary<Guid, PunchType> makeupSides, Func<PunchRecord, bool> dropped, TimeZoneInfo tz, DateOnly periodFrom,
        Func<DateOnly, (bool? ScheduledCrossesMidnight, bool ShiftMismatch)> dayFacts)
    {
        var (pairingPunches, pairingDays) = Inputs(punches, days, makeupSides, dropped, tz);
        var withFacts = pairingDays.Select(d => { var (crosses, mismatch) = dayFacts(d.Date); return d with { ScheduledCrossesMidnight = crosses, ShiftMismatch = mismatch }; }).ToList();
        return ActualShiftPairing.Pair(pairingPunches, withFacts, periodFrom);
    }

    private static (List<PairingPunch> Punches, List<PairingDay> Days) Inputs(IReadOnlyList<PunchRecord> punches, IReadOnlyList<(EmployeeDaySchedule Schedule, Shift? Shift)> days,
        IReadOnlyDictionary<Guid, PunchType> makeupSides, Func<PunchRecord, bool> dropped, TimeZoneInfo tz)
    {
        var kept = punches.Where(p => !dropped(p)).ToList();
        var superseded = new HashSet<Guid>();
        foreach (var (s, _) in days)
            superseded.UnionWith(CalibrationSupersede.Resolve(kept.Where(p => p.PunchTimeUtc >= s.WindowStartUtc && p.PunchTimeUtc < s.WindowEndUtc)));

        var pairingPunches = punches.Select(p => new PairingPunch(p.Id.ToString(), LocalTime.ToLocal(p.PunchTimeUtc, tz),
            makeupSides.TryGetValue(p.Id, out var side) ? side : p.WeComSide,
            dropped(p) || superseded.Contains(p.Id) || p.Kind != PunchKind.Normal)).ToList();
        return (pairingPunches, days.Select(d => DayOf(d.Schedule, d.Shift, tz)).ToList());
    }
}

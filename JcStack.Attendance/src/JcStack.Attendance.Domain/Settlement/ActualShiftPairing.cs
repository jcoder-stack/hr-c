using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Settlement;

/// <summary>参与配对的一张卡。Key 相同即同一张卡（各天打卡窗口重叠时会出现两份）；<paramref name="Excluded"/> 为作废或被校准取代。</summary>
public sealed record PairingPunch(string Key, DateTime AtLocal, PunchType? Side, bool Excluded);

/// <summary>
/// 配对与贴标签要用的一天：排班归属窗口（本地，左闭右开）与当天排班事实。
/// 没有排班行时窗口为 null、<paramref name="Workday"/> 为 false；<paramref name="ScheduledCrossesMidnight"/> 为 null 表示不知道排的班跨不跨零点。
/// </summary>
public sealed record PairingDay(DateOnly Date, DateTime? WindowStartLocal, DateTime? WindowEndLocal, bool Workday, bool? ScheduledCrossesMidnight, bool ShiftMismatch, bool FreeShift);

/// <summary>一对卡及它归属的那一天。</summary>
public sealed record PunchPair(PairingPunch In, PairingPunch Out, DateOnly Owner);

/// <summary>配对结果：卡对与没配上对的卡。自由打卡班窗口里的卡不在其中，周期第一天的上月夜班下班卡也不在其中。</summary>
public sealed record PairingResult(IReadOnlyList<PunchPair> Pairs, IReadOnlyList<PairingPunch> Unpaired);

/// <summary>一天的实际班：日 / 夜 / 不标，首张上班卡与末张下班卡（本地），以及没配上对的卡。</summary>
public sealed record ActualShift(ActualShiftLabel? Label, DateTime? Start, DateTime? End, IReadOnlyList<PairingPunch> Unpaired);

/// <summary>
/// 按实际打卡配对，按排班贴日 / 夜标签。配对只用打卡自带的上 / 下班、排班归属窗口与「一对卡不满 24 小时」这条钟表事实，不设任何时间阈值。
/// </summary>
public static class ActualShiftPairing
{
    /// <summary>
    /// 每张下班卡配它之前最近的上班卡；一对卡归上班卡那天。跨零点的卡对之后、同一天的卡对，上班卡仍在夜班那天的归属窗口里才算夜班后半段。
    /// </summary>
    public static PairingResult PairPunches(IEnumerable<PairingPunch> punches, IReadOnlyList<PairingDay> days, DateOnly periodFrom)
    {
        var byDate = ByDate(days);
        // 自由打卡班的上 / 下是企微按打卡次序贴的，不代表方向，交给贴标签按首末卡处理
        var cards = Distinct(punches).Where(p => FreeShiftDayOf(p, days) == null).ToList();
        var unpaired = cards.Where(p => p.Side == null).ToList();

        var pairs = new List<PunchPair>();
        var open = new List<PairingPunch>();
        var anyCheckIn = false;
        (DateOnly Date, DateOnly Owner)? nightEnd = null;
        foreach (var card in cards.Where(p => p.Side != null).OrderBy(p => p.AtLocal).ThenBy(p => p.Key, StringComparer.Ordinal))
        {
            if (card.Side == PunchType.CheckIn) { open.Add(card); anyCheckIn = true; continue; }
            PairingPunch? checkIn = open.Count > 0 ? open[^1] : null;
            if (checkIn != null) open.RemoveAt(open.Count - 1);
            unpaired.AddRange(open);
            open.Clear();

            if (checkIn == null)
            {
                // 周期第一天开头没有上班卡的下班卡，是上月最后一晚夜班的结束，不算未配对
                if (!anyCheckIn && DateOf(card) == periodFrom) nightEnd = (periodFrom, periodFrom.AddDays(-1));
                else unpaired.Add(card);
                continue;
            }
            // 一个班不会连上 24 小时：隔了这么久的上、下班卡是中间漏了卡，不是同一个班
            if (card.AtLocal - checkIn.AtLocal >= TimeSpan.FromDays(1))
            {
                unpaired.Add(checkIn);
                unpaired.Add(card);
                continue;
            }

            var inDate = DateOf(checkIn);
            DateOnly owner;
            if (DateOf(card) != inDate)
            {
                owner = inDate;
                nightEnd = (DateOf(card), inDate);
            }
            else if (nightEnd is { } end && end.Date == inDate && StillInNight(checkIn.AtLocal, end.Owner, inDate, byDate))
            {
                owner = end.Owner;
            }
            else
            {
                owner = inDate;
                nightEnd = null;
            }
            pairs.Add(new PunchPair(checkIn, card, owner));
        }
        unpaired.AddRange(open);
        return new PairingResult(pairs, Ordered(unpaired));
    }

    /// <summary>
    /// 配对后按天贴标签：工作日、后端没判班次与打卡不符、首对上班卡落在当天归属窗口里时，这对卡就是排的那个班，按班次跨不跨零点标日 / 夜；
    /// 其余天按「卡对跨零点即夜」。自由打卡班取窗口里首末两张卡为时段。
    /// </summary>
    public static IReadOnlyDictionary<DateOnly, ActualShift> Pair(IEnumerable<PairingPunch> punches, IReadOnlyList<PairingDay> days, DateOnly periodFrom)
    {
        var cards = Distinct(punches);
        var paired = PairPunches(cards, days, periodFrom);
        var byDate = ByDate(days);

        // 上月那段夜班的后半段不归本周期任何一天
        var owned = paired.Pairs.Where(p => p.Owner >= periodFrom).GroupBy(p => p.Owner).ToDictionary(g => g.Key, g => g.ToList());
        var unpaired = paired.Unpaired.GroupBy(DateOf).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var day in days.Where(d => d.FreeShift))
        {
            var free = cards.Where(p => FreeShiftDayOf(p, days) == day).OrderBy(p => p.AtLocal).ToList();
            if (free.Count >= 2) (owned.TryGetValue(day.Date, out var list) ? list : owned[day.Date] = new()).Add(new PunchPair(free[0], free[^1], day.Date));
            else if (free.Count == 1) (unpaired.TryGetValue(DateOf(free[0]), out var list) ? list : unpaired[DateOf(free[0])] = new()).Add(free[0]);
        }

        var result = new Dictionary<DateOnly, ActualShift>();
        foreach (var date in days.Select(d => d.Date).Concat(unpaired.Keys).Concat(owned.Keys).Distinct())
        {
            var list = owned.GetValueOrDefault(date)?.OrderBy(p => p.In.AtLocal).ToList();
            result[date] = new ActualShift(list == null ? null : LabelOf(byDate.GetValueOrDefault(date), list),
                list?[0].In.AtLocal, list?.Max(p => p.Out.AtLocal),
                unpaired.TryGetValue(date, out var u) ? Ordered(u) : new List<PairingPunch>());
        }
        return result;
    }

    private static ActualShiftLabel LabelOf(PairingDay? day, List<PunchPair> pairs)
    {
        // 白班加班过零点仍是白班；只有排班说明不了这对卡（判了不符、休息、没排班、班次未知）时才看跨没跨零点
        if (day is { Workday: true, FreeShift: false, ShiftMismatch: false, ScheduledCrossesMidnight: { } crosses } && InWindow(day, pairs[0].In.AtLocal))
            return crosses ? ActualShiftLabel.Night : ActualShiftLabel.Day;
        return pairs.Any(p => DateOf(p.In) != DateOf(p.Out)) ? ActualShiftLabel.Night : ActualShiftLabel.Day;
    }

    /// <summary>
    /// 夜班下班那天的卡对，上班卡还在夜班那天的归属窗口里才是这段夜班的后半段；进了自己那天的窗口就是自己那天的班。
    /// 夜班那天没有窗口（如周期第一天之前的上月最后一晚），或不是工作日（休息日的自然日窗口到零点就止，收不住后半夜）时，
    /// 看上班卡是否早于自己那天的窗口开始。
    /// </summary>
    private static bool StillInNight(DateTime checkInAt, DateOnly owner, DateOnly date, IReadOnlyDictionary<DateOnly, PairingDay> byDate)
    {
        if (byDate.TryGetValue(owner, out var night) && night.Workday && night.WindowEndLocal is { } end) return checkInAt < end;
        return byDate.TryGetValue(date, out var own) && own.WindowStartLocal is { } start && checkInAt < start;
    }

    // 被取代是按各天窗口分别算的，同一张卡的几份副本可能不一致：任一份作废或被取代就排除
    private static List<PairingPunch> Distinct(IEnumerable<PairingPunch> punches)
        => punches.GroupBy(p => p.Key).Where(g => !g.Any(p => p.Excluded)).Select(g => g.First()).ToList();

    private static PairingDay? FreeShiftDayOf(PairingPunch punch, IReadOnlyList<PairingDay> days)
        => days.FirstOrDefault(d => d.FreeShift && InWindow(d, punch.AtLocal));

    private static bool InWindow(PairingDay day, DateTime at)
        => day.WindowStartLocal is { } start && day.WindowEndLocal is { } end && start <= at && at < end;

    private static Dictionary<DateOnly, PairingDay> ByDate(IReadOnlyList<PairingDay> days)
        => days.GroupBy(d => d.Date).ToDictionary(g => g.Key, g => g.First());

    private static List<PairingPunch> Ordered(IEnumerable<PairingPunch> punches)
        => punches.OrderBy(p => p.AtLocal).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();

    private static DateOnly DateOf(PairingPunch punch) => DateOnly.FromDateTime(punch.AtLocal);
}

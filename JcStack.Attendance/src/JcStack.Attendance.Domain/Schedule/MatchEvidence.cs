using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Schedule;

/// <summary>参与匹配的单据时段；<paramref name="StartLocal"/> 为空表示按天、没写时刻。
/// <paramref name="DroppedOn"/> 是核算因提交过了截止而不认这张单的日子，匹配在这些天同样不认它。</summary>
public sealed record MatchRequest(DateTime? StartLocal, DateTime? EndLocal, DateOnly DateFrom, DateOnly DateTo, IReadOnlySet<DateOnly>? DroppedOn = null)
{
    public bool AppliesOn(DateOnly date) => DroppedOn?.Contains(date) != true;
}

/// <summary>参与匹配的一张上班卡（租户本地时间）；<paramref name="Paired"/> 为按个人日历「打卡」视角同一条配对规则配上了下班卡，
/// <paramref name="PairHasInvalid"/> 为配上的这对卡里有企微标失效的卡（校准卡不算失效）。</summary>
public sealed record MatchCheckIn(DateTime AtLocal, bool Paired, bool PairHasInvalid = false);

/// <summary>参与匹配的一张下班卡（租户本地时间）；<paramref name="PairedInLocal"/> 是它配上的上班卡时刻，没配上为空。</summary>
public sealed record MatchCheckOut(DateTime AtLocal, DateTime? PairedInLocal);

/// <summary>匹配所需的证据，时刻均为租户本地时间。<paramref name="CheckIns"/> 与 <paramref name="CheckOuts"/> 是已剔除作废、未通过等无效记录后的上 / 下班卡。</summary>
public sealed record MatchEvidence(IReadOnlyList<MatchCheckIn> CheckIns, IReadOnlyList<MatchRequest> Requests, IReadOnlyList<MatchCheckOut>? CheckOuts = null)
{
    public static readonly MatchEvidence Empty = new(Array.Empty<MatchCheckIn>(), Array.Empty<MatchRequest>(), Array.Empty<MatchCheckOut>());

    /// <summary>按核算同一口径筛出上班卡：先剔掉 <paramref name="dropped"/>（见 <see cref="PunchPairingFacts.Dropper"/>）与外勤卡，
    /// 再剔掉被同一自然日同侧校准卡取代的失效卡；打卡类型取 <paramref name="extraSides"/>（补卡单与纠正补卡选的上 / 下班），没有再取企微类型，都没有的卡不参与。
    /// 上 / 下班卡一起按 <see cref="ActualShiftPairing.PairPunches"/> 配对，标出每张上班卡是否配上对、配上的那对里有没有企微失效卡。
    /// 单据只看时刻：按小时的请假与外出带开始时刻，按半天的请假与出差没有时刻；<paramref name="droppedDates"/> 按单据 Id 给出核算逐日剔掉它的日子。</summary>
    public static MatchEvidence From(IReadOnlyList<PunchRecord> punches, IReadOnlyDictionary<Guid, PunchType> extraSides, Func<PunchRecord, bool> dropped,
        IReadOnlyList<LeaveRequest> leaves, IReadOnlyList<OutingRequest> outings, IReadOnlyList<BusinessTripRequest> trips, TimeZoneInfo tz,
        IReadOnlyDictionary<Guid, IReadOnlySet<DateOnly>>? droppedDates = null)
    {
        IReadOnlySet<DateOnly>? Dropped(Guid requestId) => droppedDates?.GetValueOrDefault(requestId);

        var kept = punches.Where(p => !dropped(p) && p.Kind == PunchKind.Normal).ToList();
        var superseded = kept.GroupBy(p => LocalTime.ToLocalDate(p.PunchTimeUtc, tz))
            .SelectMany(g => CalibrationSupersede.Resolve(g)).ToHashSet();
        var sided = kept
            .Where(p => !superseded.Contains(p.Id))
            .Select(p => (Punch: p, Side: extraSides.TryGetValue(p.Id, out var side) ? side : p.WeComSide))
            .Where(x => x.Side != null)
            .Select(x => new PairingPunch(x.Punch.Id.ToString("N"), LocalTime.ToLocal(x.Punch.PunchTimeUtc, tz), x.Side, false))
            .ToList();
        // 排班日只影响自由打卡班与卡对归属，判断上班卡配没配上对用不到
        var pairs = ActualShiftPairing.PairPunches(sided, Array.Empty<PairingDay>(), DateOnly.MinValue).Pairs;
        var invalid = kept.Where(p => p.WeComMark == WeComPunchMark.Invalid).Select(p => p.Id.ToString("N")).ToHashSet();
        var paired = pairs.ToDictionary(p => p.In.Key, p => invalid.Contains(p.In.Key) || invalid.Contains(p.Out.Key));
        var inOf = pairs.ToDictionary(p => p.Out.Key, p => p.In.AtLocal);
        var checkIns = sided
            .Where(p => p.Side == PunchType.CheckIn)
            .Select(p => new MatchCheckIn(p.AtLocal, paired.ContainsKey(p.Key), paired.GetValueOrDefault(p.Key)))
            .OrderBy(c => c.AtLocal)
            .ToList();
        var checkOuts = sided
            .Where(p => p.Side == PunchType.CheckOut)
            .Select(p => new MatchCheckOut(p.AtLocal, inOf.TryGetValue(p.Key, out var inAt) ? inAt : null))
            .OrderBy(c => c.AtLocal)
            .ToList();

        var requests = new List<MatchRequest>();
        foreach (var l in leaves)
            requests.Add(l.Granularity == RequestGranularity.Hourly && l.StartUtc is { } start
                ? new MatchRequest(LocalTime.ToLocal(start, tz), l.EndUtc is { } end ? LocalTime.ToLocal(end, tz) : null, l.DateFrom, l.DateTo, Dropped(l.Id))
                : new MatchRequest(null, null, l.DateFrom, l.DateTo, Dropped(l.Id)));
        foreach (var o in outings)
            requests.Add(new MatchRequest(LocalTime.ToLocal(o.StartUtc, tz), LocalTime.ToLocal(o.EndUtc, tz), o.DateFrom, o.DateTo, Dropped(o.Id)));
        foreach (var t in trips)
            requests.Add(new MatchRequest(null, null, t.DateFrom, t.DateTo, Dropped(t.Id)));
        return new MatchEvidence(checkIns, requests, checkOuts);
    }
}

/// <summary><paramref name="MatchedCheckInLocal"/> 是定下班次的那张上班卡（租户本地时间），只有按打卡匹配时才有。</summary>
public sealed record ShiftMatchResult(Guid ShiftId, ScheduleDecidedBy DecidedBy, DateTime? MatchedCheckInLocal = null);

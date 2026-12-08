using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Timing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class MatchEvidence_Tests
{
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static readonly DateOnly D = new(2026, 7, 14);

    private static DateTime Local(int dayOffset, int h, int m) => D.AddDays(dayOffset).ToDateTime(new TimeOnly(h, m));
    private static DateTime Utc(int dayOffset, int h, int m) => LocalTime.ToUtc(Local(dayOffset, h, m), Tz);

    private static PunchRecord Punch(int dayOffset, int h, int m, PunchType? side, WeComPunchMark mark = WeComPunchMark.None, PunchSource source = PunchSource.WeCom)
    {
        var p = new PunchRecord(Guid.NewGuid(), null, Emp, Utc(dayOffset, h, m), source, PunchKind.Normal, Guid.NewGuid().ToString("N"), null, null);
        return side == null && mark == WeComPunchMark.None ? p : p.SetWeComMarks(side, mark);
    }

    private static MakeupRequest Makeup(int h, int m, ImportedRequestStatus status, PunchRecord? created)
    {
        var r = new MakeupRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null).SetDetails(D, PunchType.CheckIn, null, Utc(0, h, m)).LinkPunch(created?.Id);
        r.SetStatus(status);
        return r;
    }

    private sealed record Case(List<PunchRecord> Punches, Dictionary<Guid, PunchType> Sides, Func<PunchRecord, bool> Dropped, DateTime[] Expected);

    private static Func<PunchRecord, bool> Dropper(IReadOnlySet<Guid>? voided = null, IEnumerable<MakeupRequest>? makeups = null)
        => PunchPairingFacts.Dropper(voided ?? new HashSet<Guid>(), new HashSet<Guid>(), makeups == null ? MakeupMinutes.None : MakeupMinutes.From(makeups));

    private static Case Build(string id)
    {
        switch (id)
        {
            case "M9":
                return new Case(new() { Punch(0, 11, 42, PunchType.CheckOut), Punch(0, 17, 35, PunchType.CheckOut) }, new(), Dropper(), Array.Empty<DateTime>());
            case "M10":
            {
                var voided = Punch(0, 7, 55, PunchType.CheckIn);
                var punches = new List<PunchRecord> { voided, Punch(0, 19, 50, PunchType.CheckIn), Punch(1, 2, 5, PunchType.CheckOut), Punch(1, 3, 55, PunchType.CheckIn), Punch(1, 8, 5, PunchType.CheckOut) };
                return new Case(punches, new(), Dropper(voided: new HashSet<Guid> { voided.Id }), new[] { Local(0, 19, 50), Local(1, 3, 55) });
            }
            case "M11":
            {
                // 企微明细里没撤掉的补卡：补卡单未通过，同一分钟的卡剔掉
                var punch = Punch(0, 7, 55, PunchType.CheckIn);
                return new Case(new() { punch, Punch(0, 17, 35, PunchType.CheckOut) }, new(), Dropper(makeups: new[] { Makeup(7, 55, ImportedRequestStatus.Rejected, null) }), Array.Empty<DateTime>());
            }
            case "M12":
            {
                var made = Punch(0, 7, 55, null, source: PunchSource.Makeup);
                var makeup = Makeup(7, 55, ImportedRequestStatus.Approved, made);
                var punches = new List<PunchRecord> { made, Punch(0, 11, 42, PunchType.CheckOut), Punch(0, 13, 5, PunchType.CheckIn), Punch(0, 17, 35, PunchType.CheckOut) };
                return new Case(punches, new() { [made.Id] = PunchType.CheckIn }, Dropper(makeups: new[] { makeup }), new[] { Local(0, 7, 55), Local(0, 13, 5) });
            }
            case "M13":
                return new Case(new() { Punch(0, 7, 55, null), Punch(0, 19, 50, PunchType.CheckIn) }, new(), Dropper(), new[] { Local(0, 19, 50) });
            case "M14":
                return new Case(new() { Punch(0, 7, 55, PunchType.CheckIn, WeComPunchMark.Invalid), Punch(0, 19, 50, PunchType.CheckIn, WeComPunchMark.Calibrated) }, new(), Dropper(), new[] { Local(0, 19, 50) });
            case "M15":
            {
                var manual = Punch(0, 19, 50, null, source: PunchSource.Manual);
                return new Case(new() { manual, Punch(1, 8, 5, PunchType.CheckOut) }, new() { [manual.Id] = PunchType.CheckIn }, Dropper(), new[] { Local(0, 19, 50) });
            }
            case "M16":
                return new Case(new() { Punch(0, 19, 50, null, source: PunchSource.Manual) }, new(), Dropper(), Array.Empty<DateTime>());
            default:
                throw new ArgumentOutOfRangeException(nameof(id));
        }
    }

    [Theory]
    [InlineData("M9")]
    [InlineData("M10")]
    [InlineData("M11")]
    [InlineData("M12")]
    [InlineData("M13")]
    [InlineData("M14")]
    [InlineData("M15")]
    [InlineData("M16")]
    public void Filters_Like_Calculation(string scenario)
    {
        var c = Build(scenario);
        var evidence = MatchEvidence.From(c.Punches, c.Sides, c.Dropped, Array.Empty<LeaveRequest>(), Array.Empty<OutingRequest>(), Array.Empty<BusinessTripRequest>(), Tz);
        evidence.CheckIns.Select(x => x.AtLocal).OrderBy(t => t).ShouldBe(c.Expected);
    }

    /// <summary>配对与个人日历「打卡」视角同一条规则：下班卡配它之前最近的上班卡，之前还开着的上班卡就此没配上对，一对卡不满 24 小时。</summary>
    [Theory]
    [InlineData("M17", "0.07:31上 0.19:45上 1.00:00下 1.01:20上 1.08:00下", "0.19:45 1.01:20")]
    [InlineData("M18", "0.07:31上", "")]
    [InlineData("M19", "0.19:45上 1.01:20上 1.08:00下", "1.01:20")]
    [InlineData("over 24h", "0.07:31上 1.08:00下", "")]
    public void Marks_CheckIns_Paired_By_The_Punch_View_Rule(string scenario, string cards, string expectedPaired)
    {
        // "1.01:20" → D+1 01:20
        static DateTime Parse(string t) => Local(int.Parse(t[..t.IndexOf('.')]), 0, 0) + TimeOnly.Parse(t[(t.IndexOf('.') + 1)..]).ToTimeSpan();
        var punches = cards.Split(' ').Select(t =>
        {
            var at = Parse(t[..^1]);
            return Punch((at.Date - D.ToDateTime(TimeOnly.MinValue)).Days, at.Hour, at.Minute, t[^1] == '上' ? PunchType.CheckIn : PunchType.CheckOut);
        }).ToList();

        var evidence = MatchEvidence.From(punches, new Dictionary<Guid, PunchType>(), Dropper(), Array.Empty<LeaveRequest>(), Array.Empty<OutingRequest>(), Array.Empty<BusinessTripRequest>(), Tz);

        var expected = expectedPaired.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Parse);
        evidence.CheckIns.Where(c => c.Paired).Select(c => c.AtLocal).ShouldBe(expected, scenario);
        evidence.CheckIns.Count.ShouldBe(punches.Count(p => p.WeComSide == PunchType.CheckIn), scenario);
    }

    /// <summary>卡对里上、下任一张是企微失效卡，这对就带失效标记；校准卡与普通卡一样算有效。</summary>
    [Theory]
    [InlineData("两张都失效", WeComPunchMark.Invalid, WeComPunchMark.Invalid, true)]
    [InlineData("只有下班卡失效", WeComPunchMark.None, WeComPunchMark.Invalid, true)]
    [InlineData("只有上班卡失效", WeComPunchMark.Invalid, WeComPunchMark.None, true)]
    [InlineData("校准卡", WeComPunchMark.Calibrated, WeComPunchMark.Calibrated, false)]
    [InlineData("普通卡", WeComPunchMark.None, WeComPunchMark.None, false)]
    public void Marks_Pairs_Holding_WeCom_Invalid_Cards(string scenario, WeComPunchMark inMark, WeComPunchMark outMark, bool expectInvalid)
    {
        var punches = new List<PunchRecord> { Punch(0, 7, 43, PunchType.CheckIn, inMark), Punch(0, 9, 2, PunchType.CheckOut, outMark) };

        var evidence = MatchEvidence.From(punches, new Dictionary<Guid, PunchType>(), Dropper(), Array.Empty<LeaveRequest>(), Array.Empty<OutingRequest>(), Array.Empty<BusinessTripRequest>(), Tz);

        var checkIn = evidence.CheckIns.ShouldHaveSingleItem(scenario);
        checkIn.Paired.ShouldBeTrue(scenario);
        checkIn.PairHasInvalid.ShouldBe(expectInvalid, scenario);
    }

    [Fact]
    public void Timed_Requests_Keep_Their_Start_And_Day_Requests_Do_Not()
    {
        var hourly = new LeaveRequest(Guid.NewGuid(), null, Emp, "L1", null)
            .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, D, D.AddDays(1), null, null, Utc(0, 20, 0), Utc(1, 8, 0), "12小时", 12, DurationUnit.Hours);
        var halfDay = new LeaveRequest(Guid.NewGuid(), null, Emp, "L2", null)
            .SetDetails(LeaveType.Annual, null, RequestGranularity.HalfDay, D, D, DayPart.Morning, DayPart.Morning, null, null, "0.5天", 0.5m, DurationUnit.Days);
        var outing = new OutingRequest(Guid.NewGuid(), null, Emp, "O1", null).SetDetails(D, D, Utc(0, 9, 0), Utc(0, 11, 0), null, "2小时", 2, DurationUnit.Hours);
        var trip = new BusinessTripRequest(Guid.NewGuid(), null, Emp, "T1", null).SetDetails(D, D.AddDays(2), DayPart.Morning, DayPart.Afternoon, null, "3天", 3, DurationUnit.Days);

        var evidence = MatchEvidence.From(Array.Empty<PunchRecord>(), new Dictionary<Guid, PunchType>(), _ => false, new[] { hourly, halfDay }, new[] { outing }, new[] { trip }, Tz);

        evidence.Requests.ShouldBe(new[]
        {
            new MatchRequest(Local(0, 20, 0), Local(1, 8, 0), D, D.AddDays(1)),
            new MatchRequest(null, null, D, D),
            new MatchRequest(Local(0, 9, 0), Local(0, 11, 0), D, D),
            new MatchRequest(null, null, D, D.AddDays(2))
        }, ignoreOrder: true);
    }

    [Fact]
    public void Requests_Carry_The_Days_They_Were_Cut_Off()
    {
        var trip = new BusinessTripRequest(Guid.NewGuid(), null, Emp, "T1", null).SetDetails(D, D.AddDays(2), DayPart.Morning, DayPart.Afternoon, null, "3天", 3, DurationUnit.Days);
        var outing = new OutingRequest(Guid.NewGuid(), null, Emp, "O1", null).SetDetails(D, D, Utc(0, 9, 0), Utc(0, 11, 0), null, "2小时", 2, DurationUnit.Hours);
        var cut = new Dictionary<Guid, IReadOnlySet<DateOnly>> { [trip.Id] = new HashSet<DateOnly> { D.AddDays(2) } };

        var evidence = MatchEvidence.From(Array.Empty<PunchRecord>(), new Dictionary<Guid, PunchType>(), _ => false, Array.Empty<LeaveRequest>(), new[] { outing }, new[] { trip }, Tz, cut);

        var tripEvidence = evidence.Requests.Single(r => r.StartLocal == null);
        tripEvidence.AppliesOn(D.AddDays(1)).ShouldBeTrue();
        tripEvidence.AppliesOn(D.AddDays(2)).ShouldBeFalse();
        evidence.Requests.Single(r => r.StartLocal != null).AppliesOn(D).ShouldBeTrue();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Request;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Correction.BulkMakeup;

/// <summary>日结果里的一段，只取判缺卡要的几个值。</summary>
public sealed record MakeupSegmentSource(int Index, DateTime PlannedStartUtc, DateTime PlannedEndUtc, DateTime? CheckInUtc, DateTime? CheckOutUtc, int AbsentMinutes, AttendanceIssueFlags Flags)
{
    /// <summary>缺卡标志，或整段没打卡被记了旷工（核算对整段无卡记旷工、不记缺卡）。</summary>
    public bool NeedsMakeup => (Flags & (AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut)) != AttendanceIssueFlags.None
                               || (CheckInUtc == null && CheckOutUtc == null && AbsentMinutes > 0);
}

/// <summary>某人某天的日结果，<see cref="Segments"/> 是这天的全部段。</summary>
public sealed record MakeupDaySource(Guid EmployeeId, DateOnly Date, Guid? AttendanceGroupId, Guid? ShiftId, int PunchCount, IReadOnlyList<MakeupSegmentSource> Segments);

public enum MakeupCardState
{
    Missing = 0,
    Punched = 1,
    /// <summary>这一段有，但这张卡不用打（如整段被假勤盖住）。</summary>
    NotNeeded = 2
}

/// <summary>一天里一段的上班或下班卡；<see cref="Segment"/> 从 1 起，是工作表里「第N段」的 N。时刻都是租户本地时间。</summary>
public sealed record MakeupCard(int Segment, PunchType Side, MakeupCardState State, DateTime ExpectedLocal, DateTime? PunchedLocal);

/// <summary>要补卡的一天：<see cref="Cards"/> 是班次每段的上下班两张卡，班次没有的段不在里面。</summary>
public sealed record MissingCardDay(Guid EmployeeId, DateOnly Date, Guid? AttendanceGroupId, Guid? ShiftId, BulkMakeupCategory Category, IReadOnlyList<MakeupCard> Cards)
{
    public IEnumerable<MakeupCard> Missing => Cards.Where(c => c.State == MakeupCardState.Missing);

    public int SegmentCount => Cards.Count == 0 ? 0 : Cards.Max(c => c.Segment);

    public MakeupCard? Find(int segment, PunchType side) => Cards.FirstOrDefault(c => c.Segment == segment && c.Side == side);
}

/// <param name="Corrections">生效中的纠正。</param>
/// <param name="WeComNoRecord">企微无打卡记录的待处理日。</param>
public sealed record MissingCardInput(IReadOnlyCollection<MakeupDaySource> Days, IReadOnlyCollection<AttendanceCorrection> Corrections, IReadOnlyList<ClosedRange> Closed,
    IReadOnlySet<(Guid EmployeeId, DateOnly Date)> WeComNoRecord, TimeZoneInfo Zone);

/// <summary>批量补卡要列出的日子、每天缺哪几张卡、归哪一类。</summary>
public static class MissingCards
{
    public static List<MissingCardDay> Judge(MissingCardInput input)
    {
        var concluded = ConcludedCorrections.Days(input.Corrections);
        var result = new List<MissingCardDay>();
        foreach (var day in input.Days)
        {
            if (input.Closed.Covers(day.Date)) continue;
            if (concluded.Contains((day.EmployeeId, day.Date))) continue;
            var segments = day.Segments.OrderBy(s => s.Index).ToList();
            var cards = segments.SelectMany((s, i) => CardsOf(s, i + 1, input.Zone)).ToList();
            if (!cards.Any(c => c.State == MakeupCardState.Missing)) continue;
            result.Add(new MissingCardDay(day.EmployeeId, day.Date, day.AttendanceGroupId, day.ShiftId, Categorize(input, day, segments), cards));
        }
        return result.OrderBy(d => d.Date).ThenBy(d => d.EmployeeId).ToList();
    }

    private static IEnumerable<MakeupCard> CardsOf(MakeupSegmentSource s, int ordinal, TimeZoneInfo zone)
    {
        yield return Card(s, ordinal, PunchType.CheckIn, s.PlannedStartUtc, s.CheckInUtc, zone);
        yield return Card(s, ordinal, PunchType.CheckOut, s.PlannedEndUtc, s.CheckOutUtc, zone);
    }

    private static MakeupCard Card(MakeupSegmentSource s, int ordinal, PunchType side, DateTime expectedUtc, DateTime? punchedUtc, TimeZoneInfo zone)
    {
        var state = punchedUtc != null ? MakeupCardState.Punched : s.NeedsMakeup ? MakeupCardState.Missing : MakeupCardState.NotNeeded;
        return new MakeupCard(ordinal, side, state, LocalTime.ToLocal(expectedUtc, zone), punchedUtc is { } at ? LocalTime.ToLocal(at, zone) : null);
    }

    private static BulkMakeupCategory Categorize(MissingCardInput input, MakeupDaySource day, IReadOnlyList<MakeupSegmentSource> segments)
    {
        if (input.WeComNoRecord.Contains((day.EmployeeId, day.Date))) return BulkMakeupCategory.WeComNoRecord;
        var needing = segments.Where(s => s.NeedsMakeup).ToList();
        if (day.PunchCount == 0 && needing.All(s => s.CheckInUtc == null && s.CheckOutUtc == null)) return BulkMakeupCategory.AllMissing;
        return needing.Any(s => s.CheckInUtc == null) ? BulkMakeupCategory.MissingCheckIn : BulkMakeupCategory.MissingCheckOut;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Correction.BulkMakeup;

/// <summary>批量补卡列哪些天、每天缺哪几张卡、归哪一类，必须与日结果的段对得上：列错了 HR 就会补错卡或漏补。</summary>
public class MissingCards_Tests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
    private static readonly DateOnly Date = new(2026, 11, 4);
    private static readonly Guid A = Guid.NewGuid();

    private static DateTime Utc(double localHours) => Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(localHours - 8);

    private static MakeupSegmentSource Segment(int index, double start, double end, double? checkIn = null, double? checkOut = null, int absent = 0,
        AttendanceIssueFlags flags = AttendanceIssueFlags.None)
        => new(index, Utc(start), Utc(end), checkIn is { } i ? Utc(i) : null, checkOut is { } o ? Utc(o) : null, absent, flags);

    private static MakeupDaySource Day(int punches, params MakeupSegmentSource[] segments) => new(A, Date, null, null, punches, segments);

    private static List<MissingCardDay> Judge(MakeupDaySource day, IReadOnlyCollection<AttendanceCorrection>? corrections = null,
        IReadOnlyList<ClosedRange>? closed = null, bool weComNoRecord = false)
        => MissingCards.Judge(new MissingCardInput(new[] { day }, corrections ?? Array.Empty<AttendanceCorrection>(), closed ?? Array.Empty<ClosedRange>(),
            weComNoRecord ? new HashSet<(Guid, DateOnly)> { (A, Date) } : new HashSet<(Guid, DateOnly)>(), Zone));

    [Theory]
    [InlineData(false, true, 0, AttendanceIssueFlags.MissingCheckIn, MakeupCardState.Missing, MakeupCardState.Punched)]
    [InlineData(true, false, 0, AttendanceIssueFlags.MissingCheckOut, MakeupCardState.Punched, MakeupCardState.Missing)]
    [InlineData(false, false, 480, AttendanceIssueFlags.Absent, MakeupCardState.Missing, MakeupCardState.Missing)]
    [InlineData(false, false, 0, AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut, MakeupCardState.Missing, MakeupCardState.Missing)]
    public void A_segment_needs_makeup_when_flagged_missing_or_absent_without_any_card(bool hasIn, bool hasOut, int absent, AttendanceIssueFlags flags,
        MakeupCardState checkIn, MakeupCardState checkOut)
    {
        var day = Judge(Day(1, Segment(0, 8.5, 17.5, hasIn ? 8.4 : null, hasOut ? 17.6 : null, absent, flags))).ShouldHaveSingleItem();

        day.Find(1, PunchType.CheckIn)!.State.ShouldBe(checkIn);
        day.Find(1, PunchType.CheckOut)!.State.ShouldBe(checkOut);
        day.Missing.First().ExpectedLocal.ShouldBe(new DateTime(2026, 11, 4, hasIn ? 17 : 8, 30, 0));
    }

    [Fact]
    public void A_segment_covered_by_leave_needs_nothing()
        => Judge(Day(0, Segment(0, 8.5, 17.5))).ShouldBeEmpty();

    [Fact]
    public void Segments_are_numbered_by_index_and_a_covered_segment_is_not_needed()
    {
        var day = Judge(Day(1, Segment(1, 13.5, 17.5), Segment(0, 8.5, 12, 8.4, null, flags: AttendanceIssueFlags.MissingCheckOut))).ShouldHaveSingleItem();

        day.SegmentCount.ShouldBe(2);
        day.Find(1, PunchType.CheckOut)!.State.ShouldBe(MakeupCardState.Missing);
        day.Find(2, PunchType.CheckIn)!.State.ShouldBe(MakeupCardState.NotNeeded);
        day.Find(2, PunchType.CheckOut)!.State.ShouldBe(MakeupCardState.NotNeeded);
        day.Find(3, PunchType.CheckIn).ShouldBeNull();
    }

    [Fact]
    public void An_overnight_check_out_is_expected_on_the_next_day()
    {
        var day = Judge(Day(0, Segment(0, 20, 32, absent: 720, flags: AttendanceIssueFlags.Absent))).ShouldHaveSingleItem();
        day.Find(1, PunchType.CheckOut)!.ExpectedLocal.ShouldBe(new DateTime(2026, 11, 5, 8, 0, 0));
    }

    public static IEnumerable<object[]> Concluded() => new[]
    {
        new object[] { new ConfirmPayload(AttendanceIssueFlags.Absent, 0, 0, 480), false },
        new object[] { new ExcuseDayPayload(AttendanceIssueFlags.Absent), false },
        new object[] { new ClerkDayPayload(8m, ClerkMarks.None, "8", "文员表"), false },
        new object[] { new KeepSystemPayload(8m, ClerkMarks.None, "8", "文员表"), false },
        new object[] { new ConfirmSchedulePayload(null), true },
        new object[] { new AddPunchPayload(Utc(8.5), PunchKind.Normal), true }
    };

    [Theory]
    [MemberData(nameof(Concluded))]
    public void Days_hr_already_concluded_are_not_listed(CorrectionPayload payload, bool listed)
    {
        var correction = new AttendanceCorrection(Guid.NewGuid(), null, A, Date, Date, payload, "HR 已经核实过");
        Judge(Day(0, Segment(0, 8.5, 17.5, absent: 480, flags: AttendanceIssueFlags.Absent)), new[] { correction }).Count.ShouldBe(listed ? 1 : 0);
    }

    [Fact]
    public void Closed_days_are_not_listed()
        => Judge(Day(0, Segment(0, 8.5, 17.5, absent: 480, flags: AttendanceIssueFlags.Absent)), closed: new[] { new ClosedRange(Date, Date, "2026-11") }).ShouldBeEmpty();

    public static IEnumerable<object[]> Categories() => new[]
    {
        // 企微无打卡记录优先于全天缺卡
        new object[] { true, 0, new[] { Segment(0, 8.5, 17.5, absent: 480, flags: AttendanceIssueFlags.Absent) }, BulkMakeupCategory.WeComNoRecord },
        new object[] { false, 0, new[] { Segment(0, 8.5, 12, absent: 210, flags: AttendanceIssueFlags.Absent), Segment(1, 13.5, 17.5, absent: 240, flags: AttendanceIssueFlags.Absent) },
            BulkMakeupCategory.AllMissing },
        // 段上没有卡、当天却有卡（没配上段）：不是全天缺卡
        new object[] { false, 1, new[] { Segment(0, 8.5, 17.5, absent: 480, flags: AttendanceIssueFlags.Absent) }, BulkMakeupCategory.MissingCheckIn },
        new object[] { false, 2, new[] { Segment(0, 8.5, 12, 8.4, 12.1), Segment(1, 13.5, 17.5, absent: 240, flags: AttendanceIssueFlags.Absent) }, BulkMakeupCategory.MissingCheckIn },
        new object[] { false, 2, new[] { Segment(0, 8.5, 12, 8.4, null, flags: AttendanceIssueFlags.MissingCheckOut), Segment(1, 13.5, 17.5, null, 17.6, flags: AttendanceIssueFlags.MissingCheckIn) },
            BulkMakeupCategory.MissingCheckIn },
        new object[] { false, 1, new[] { Segment(0, 8.5, 17.5, 8.4, null, flags: AttendanceIssueFlags.MissingCheckOut) }, BulkMakeupCategory.MissingCheckOut }
    };

    [Theory]
    [MemberData(nameof(Categories))]
    public void A_day_takes_the_first_matching_category(bool weComNoRecord, int punches, MakeupSegmentSource[] segments, BulkMakeupCategory category)
        => Judge(Day(punches, segments), weComNoRecord: weComNoRecord).ShouldHaveSingleItem().Category.ShouldBe(category);
}

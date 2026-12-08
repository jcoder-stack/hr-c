using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Policy;

public class Shift_Tests
{
    private static CheckInSegment Seg(int i, double s, double e) => new(i, TimeSpan.FromHours(s), TimeSpan.FromHours(e));

    [Fact]
    public void Each_Shift_Type_Rejects_A_Configuration_It_Cannot_Hold()
    {
        Should.Throw<BusinessException>(() => Shift.CreateFixed(Guid.NewGuid(), null, "X", "X", new[] { Seg(0, 8, 12), Seg(1, 11, 17) }, 0, 0))
            .Code.ShouldBe(AttendanceErrorCodes.ShiftSegmentsInvalid);
        Should.Throw<BusinessException>(() => Shift.CreateFlexible(Guid.NewGuid(), null, "F", "F", 2, TimeSpan.FromHours(9), TimeSpan.FromHours(8), 480, null, null, 0, 0))
            .Code.ShouldBe(AttendanceErrorCodes.ShiftFlexibleConfigInvalid);

        var free = Shift.CreateFree(Guid.NewGuid(), null, "FREE", "自由打卡");
        free.Type.ShouldBe(ShiftType.Free); free.FirstSegmentStart.ShouldBe(TimeSpan.Zero); free.LastSegmentEnd.ShouldBe(TimeSpan.FromHours(24));
        Should.Throw<BusinessException>(() => free.SetSegments(new[] { Seg(0, 8, 17.5) })).Code.ShouldBe(AttendanceErrorCodes.ShiftFreeConfigInvalid);
        Should.Throw<BusinessException>(() => free.SetFlexible(2, TimeSpan.FromHours(8), TimeSpan.FromHours(9), 570, null, null)).Code.ShouldBe(AttendanceErrorCodes.ShiftFreeConfigInvalid);
    }

    [Fact]
    public void Should_Keep_Correct_Window_After_Segments_Reload_In_Reversed_Order()
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "FX-2", "两段班", new[] { Seg(0, 8, 11.67), Seg(1, 13.17, 17.5) }, 0, 0);

        var field = typeof(Shift).GetField("_segments", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var backing = (IList)field.GetValue(shift)!;
        var reversed = backing.Cast<CheckInSegment>().Reverse().ToList();
        backing.Clear();
        foreach (var seg in reversed)
            backing.Add(seg);

        shift.FirstSegmentStart.ShouldBe(TimeSpan.FromHours(8));
        shift.LastSegmentEnd.ShouldBe(TimeSpan.FromHours(17.5));
        shift.Segments.Select(s => s.Index).ShouldBe(new[] { 0, 1 });
    }

    [Theory]
    [InlineData("08:00", "17:30", null, "07:59:00", false)]
    [InlineData("08:00", "17:30", null, "18:15:00", true)]
    [InlineData("20:00", "1.08:00:00", null, "06:00:00", false)]
    [InlineData("20:00", "1.08:00:00", null, "1.06:00:00", true)]
    [InlineData("08:00", "17:30", "1.02:00:00", "1.03:00:00", false)]
    [InlineData("08:00", "17:30", "1.02:00:00", "1.02:00:00", true)]
    [InlineData("08:00", "17:30", null, "2.00:00:00", false)]
    [InlineData("08:00", "17:30", null, null, true)]
    public void Overtime_Start_Time_Must_Not_Precede_First_Segment(string start, string end, string? windowEnd, string? overtimeStart, bool accepted)
    {
        var s = TimeSpan.Parse(start);
        var e = TimeSpan.Parse(end);
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "OT", "加班班次", new[] { new CheckInSegment(0, s, e) }, 0, 0,
            punchWindowStart: windowEnd == null ? null : TimeSpan.FromHours(7), punchWindowEnd: windowEnd == null ? null : TimeSpan.Parse(windowEnd));
        TimeSpan? value = overtimeStart == null ? null : TimeSpan.Parse(overtimeStart);

        if (accepted)
        {
            shift.SetOvertimeStartTime(value);
            shift.OvertimeStartTime.ShouldBe(value);
        }
        else
        {
            var ex = Should.Throw<BusinessException>(() => shift.SetOvertimeStartTime(value));
            ex.Code.ShouldBe(AttendanceErrorCodes.ShiftSegmentsInvalid);
            shift.OvertimeStartTime.ShouldBeNull();
        }
    }

    private static Shift DayShift() => Shift.CreateFixed(Guid.NewGuid(), null, "D", "日班", new[] { Seg(0, 8, 11.67), Seg(1, 13.17, 17.5) }, 0, 0);

    [Fact]
    public void Punch_Window_Widens_The_Day_A_Punch_Can_Belong_To()
    {
        var shift = DayShift().SetPunchWindow(TimeSpan.FromHours(7), TimeSpan.FromHours(23.5));
        shift.PunchWindowStart.ShouldBe(TimeSpan.FromHours(7));
        shift.PunchWindowEnd.ShouldBe(TimeSpan.FromHours(23.5));

        shift.SetPunchWindow(null, null);
        shift.PunchWindowStart.ShouldBeNull();
        shift.PunchWindowEnd.ShouldBeNull();
    }

    [Fact]
    public void Punch_Window_Must_Contain_The_Whole_Shift_Come_In_A_Pair_And_Stop_Where_The_Next_Day_Starts()
    {
        Reason(() => DayShift().SetPunchWindow(TimeSpan.FromHours(9), TimeSpan.FromHours(23.5))).ShouldBe("NotContainingShift");
        Reason(() => DayShift().SetPunchWindow(TimeSpan.FromHours(7), TimeSpan.FromHours(17))).ShouldBe("NotContainingShift");
        Reason(() => DayShift().SetPunchWindow(TimeSpan.FromHours(7), null)).ShouldBe("Pair");

        // 次日窗口从次日 07:00 开始，本日窗口最多到次日 07:00；31 小时 = 次日 07:00 正好相接
        DayShift().SetPunchWindow(TimeSpan.FromHours(7), TimeSpan.FromHours(31)).PunchWindowEnd.ShouldBe(TimeSpan.FromHours(31));
        Reason(() => DayShift().SetPunchWindow(TimeSpan.FromHours(7), TimeSpan.FromHours(31.5))).ShouldBe("OverlapsNextDay");

        var night = Shift.CreateFixed(Guid.NewGuid(), null, "N", "夜班", new[] { Seg(0, 20, 26), Seg(1, 28, 32) }, 0, 0);
        night.SetPunchWindow(TimeSpan.FromHours(19), TimeSpan.FromHours(38)).PunchWindowEnd.ShouldBe(TimeSpan.FromHours(38));
        Reason(() => night.SetPunchWindow(TimeSpan.FromHours(19), TimeSpan.FromHours(44))).ShouldBe("OverlapsNextDay");
    }

    [Fact]
    public void A_Free_Shift_Window_Is_Where_The_Day_Starts_And_Spans_At_Most_A_Day()
    {
        Shift Free() => Shift.CreateFree(Guid.NewGuid(), null, "F", "自由");

        Free().SetPunchWindow(TimeSpan.FromHours(6), TimeSpan.FromHours(30)).PunchWindowEnd.ShouldBe(TimeSpan.FromHours(30));
        Reason(() => Free().SetPunchWindow(TimeSpan.FromHours(6), TimeSpan.FromHours(30.5))).ShouldBe("OverlapsNextDay");
        Reason(() => Free().SetPunchWindow(TimeSpan.FromHours(24), TimeSpan.FromHours(30))).ShouldBe("Range");
    }

    private static string? Reason(Action act) => Should.Throw<BusinessException>(act).Data["Reason"] as string;

    private static Shift Fixed(params CheckInSegment[] segs) => Shift.CreateFixed(Guid.NewGuid(), null, "RP", "休息", segs, 0, 0);

    [Fact]
    public void Single_Segment_Longer_Than_A_Standard_Workday_Needs_A_Rest_Period()
    {
        var shift = Fixed(Seg(0, 8, 17.5));                       // 570 分钟连续在岗
        var ex = Should.Throw<BusinessException>(() => shift.ValidateRestPeriod(480));
        ex.Code.ShouldBe(AttendanceErrorCodes.ShiftRestPeriodInvalid);
        ex.Data["Reason"].ShouldBe("Missing");
        ex.Data["NetWorkMinutes"].ShouldBe(570);

        shift.SetLunch(TimeSpan.FromHours(12), TimeSpan.FromHours(13.5));
        shift.NetWorkMinutes.ShouldBe(480);
        shift.OnSiteSpanMinutes.ShouldBe(570);
        Should.NotThrow(() => shift.ValidateRestPeriod(480));
    }

    [Fact]
    public void Rest_Between_Segments_Already_Counts_And_Is_Never_Deducted_Twice()
    {
        var shift = Fixed(Seg(0, 8, 11.67), Seg(1, 13.17, 17.5)); // 段间隙即休息
        shift.NetWorkMinutes.ShouldBe(480);
        shift.OnSiteSpanMinutes.ShouldBe(570);
        Should.NotThrow(() => shift.ValidateRestPeriod(480));

        shift.SetLunch(TimeSpan.FromHours(11.67), TimeSpan.FromHours(13.17));
        shift.NetWorkMinutes.ShouldBe(480);
    }

    [Fact]
    public void Flexible_Shift_Spans_Work_Plus_Rest_And_Cannot_Claim_Nine_And_A_Half_Hours_Of_Net_Work()
    {
        var shift = Shift.CreateFlexible(Guid.NewGuid(), null, "FL", "弹性", 2,
            TimeSpan.FromHours(8), TimeSpan.FromHours(9), 480, TimeSpan.FromHours(12), TimeSpan.FromHours(13.5), 0, 0);
        shift.NetWorkMinutes.ShouldBe(480);
        shift.OnSiteSpanMinutes.ShouldBe(570);                    // 与一小时的到岗窗口无关
        shift.LastSegmentEnd.ShouldBe(TimeSpan.FromHours(18.5));
        Should.NotThrow(() => shift.ValidateRestPeriod(480));

        var noRest = Shift.CreateFlexible(Guid.NewGuid(), null, "FL", "弹性", 2, TimeSpan.FromHours(8), TimeSpan.FromHours(9), 570, null, null, 0, 0);
        Should.Throw<BusinessException>(() => noRest.ValidateRestPeriod(480)).Data["Reason"].ShouldBe("Missing");
    }

    [Fact]
    public void A_Rest_Period_Must_Be_A_Valid_Pair_Inside_The_Shift()
    {
        var shift = Fixed(Seg(0, 8, 17.5));
        Should.Throw<BusinessException>(() => shift.SetLunch(TimeSpan.FromHours(12), null)).Data["Reason"].ShouldBe("Pair");
        Should.Throw<BusinessException>(() => shift.SetLunch(TimeSpan.FromHours(13.5), TimeSpan.FromHours(12))).Data["Reason"].ShouldBe("Range");
        Should.Throw<BusinessException>(() => Shift.CreateFree(Guid.NewGuid(), null, "FR", "自由")
            .SetLunch(TimeSpan.FromHours(12), TimeSpan.FromHours(13.5))).Data["Reason"].ShouldBe("Free");

        var fixedShift = Fixed(Seg(0, 8, 16)).SetLunch(TimeSpan.FromHours(19), TimeSpan.FromHours(20));
        Should.Throw<BusinessException>(() => fixedShift.ValidateRestPeriod(480)).Data["Reason"].ShouldBe("OutsideShift");
        var flexible = Shift.CreateFlexible(Guid.NewGuid(), null, "FL", "弹性", 2,
            TimeSpan.FromHours(8), TimeSpan.FromHours(9), 480, TimeSpan.FromHours(22), TimeSpan.FromHours(23.5), 0, 0);
        Should.Throw<BusinessException>(() => flexible.ValidateRestPeriod(480)).Data["Reason"].ShouldBe("OutsideShift");
    }

    [Fact]
    public void Only_Changing_The_Segments_Invalidates_The_Schedules()
    {
        var shift = Fixed(Seg(0, 8, 17.5));
        shift.GetLocalEvents().ShouldBeEmpty();
        shift.SetSegments(new[] { Seg(0, 8, 17.5) });
        shift.GetLocalEvents().ShouldBeEmpty();

        shift.SetSegments(new[] { Seg(0, 9, 18) });
        shift.GetLocalEvents().ShouldHaveSingleItem().EventData.ShouldBeOfType<ScheduleInvalidatedEto>();
    }

    // 班段 08:00–11:40、13:00–17:40，午休不设；休息必须整段落在一个班段内部、互不重叠
    [Theory]
    [InlineData("BreakRange", "10:10-10:00")]
    [InlineData("BreakOutsideSegment", "11:30-11:40")]
    [InlineData("BreakOutsideSegment", "08:00-08:10")]
    [InlineData("BreakOutsideSegment", "12:00-12:10")]
    [InlineData("BreakOutsideSegment", "11:30-13:10")]
    [InlineData("BreakOverlap", "10:05-10:20", "10:00-10:10")]
    public void Rest_Breaks_Must_Lie_Inside_A_Segment_Without_Overlap(string reason, params string[] breaks)
        => Should.Throw<BusinessException>(() => WithBreaks(null, breaks)).Data["Reason"].ShouldBe(reason);

    [Fact]
    public void Rest_Breaks_Must_Not_Overlap_The_Lunch()
        => Should.Throw<BusinessException>(() => WithBreaks((TimeSpan.FromHours(10), TimeSpan.FromHours(11)), "10:30-11:10")).Data["Reason"].ShouldBe("BreakOverlap");

    [Fact]
    public void Rest_Breaks_Reduce_Net_Work_But_Not_The_On_Site_Span()
    {
        var shift = WithBreaks(null, "15:30-15:40", "10:00-10:10");

        (shift.NetWorkMinutes, shift.OnSiteSpanMinutes).ShouldBe((480, 580));
    }

    private static Shift WithBreaks((TimeSpan Start, TimeSpan End)? lunch, params string[] breaks)
        => Shift.CreateFixed(Guid.NewGuid(), null, "BR", "班内休息", new[]
            {
                new CheckInSegment(0, TimeSpan.Parse("08:00"), TimeSpan.Parse("11:40")), new CheckInSegment(1, TimeSpan.Parse("13:00"), TimeSpan.Parse("17:40"))
            }, 0, 0, lunch?.Start, lunch?.End,
            restBreaks: breaks.Select(b => b.Split('-')).Select(x => new ShiftRestBreak(TimeSpan.Parse(x[0]), TimeSpan.Parse(x[1]))).ToList());
}

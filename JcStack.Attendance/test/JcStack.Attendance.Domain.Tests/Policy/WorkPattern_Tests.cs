using System;
using System.Linq;
using JcStack.Attendance.Policy;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Policy;

public class WorkPattern_Tests
{
    private static readonly Guid Day = Guid.Parse("33333333-0000-0000-0000-000000000001");
    private static readonly Guid Night = Guid.Parse("33333333-0000-0000-0000-000000000002");
    private static readonly Guid Third = Guid.Parse("33333333-0000-0000-0000-000000000003");
    private static readonly DateOnly Anchor = new(2026, 6, 1);   // 周一
    private static WorkPattern TwoWeekRotation => WorkPattern.Rotation(new[] { Day, Night }, new[] { DayOfWeek.Sunday }, 2, Anchor);

    [Fact]
    public void Weekly_Should_Return_Shift_On_Workday_And_Null_On_Rest_Day()
    {
        var p = WorkPattern.Weekly(Day, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday });
        p.ShiftIdOn(new DateOnly(2026, 5, 4)).ShouldBe(Day);     // 周一
        p.ShiftIdOn(new DateOnly(2026, 5, 2)).ShouldBeNull();    // 周六
        p.RestDays.ShouldBe(new[] { DayOfWeek.Sunday, DayOfWeek.Saturday });   // 归一成升序
    }

    [Fact]
    public void Weekly_Should_Ignore_Anchor_Override()
    {
        var p = WorkPattern.Weekly(Day, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday });
        var date = new DateOnly(2026, 5, 4);
        p.ShiftIdOn(date, new DateOnly(2026, 3, 16)).ShouldBe(p.ShiftIdOn(date));
    }

    [Fact]
    public void AlternatingWeekly_Should_Alternate_Rest_Days_From_The_Week_Of_The_Anchor()
    {
        // 基准周只休周日，下一周休周六周日；基准前一周按第二套（负周差安全）
        var p = WorkPattern.AlternatingWeekly(Day, new[] { DayOfWeek.Sunday }, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }, new DateOnly(2026, 3, 16));
        p.ShiftIdOn(new DateOnly(2026, 3, 21)).ShouldBe(Day);
        p.ShiftIdOn(new DateOnly(2026, 3, 28)).ShouldBeNull();
        p.ShiftIdOn(new DateOnly(2026, 3, 14)).ShouldBeNull();
        p.ShiftIdOn(new DateOnly(2026, 3, 22)).ShouldBeNull();   // 两套都休周日

        // 非周一的基准归到它所在的周（3/23 那周），相邻两周仍交替
        var wednesday = new DateOnly(2026, 3, 25);
        p.ShiftIdOn(new DateOnly(2026, 3, 21), wednesday).ShouldBeNull();
        p.ShiftIdOn(new DateOnly(2026, 3, 28), wednesday).ShouldBe(Day);
        p.ShiftIdOn(new DateOnly(2026, 4, 4), wednesday).ShouldBeNull();
    }

    [Fact]
    public void Cycle_Should_Loop_Sequence_From_Anchor()
    {
        var p = WorkPattern.Cycle(new Guid?[] { Day, Day, Night, Night, null, null }, new DateOnly(2026, 3, 16));
        p.ShiftIdOn(new DateOnly(2026, 3, 16)).ShouldBe(Day);
        p.ShiftIdOn(new DateOnly(2026, 3, 18)).ShouldBe(Night);
        p.ShiftIdOn(new DateOnly(2026, 3, 20)).ShouldBeNull();
        p.ShiftIdOn(new DateOnly(2026, 3, 22)).ShouldBe(Day);
        p.ShiftIdOn(new DateOnly(2026, 3, 15)).ShouldBeNull();
        p.DefaultShiftId.ShouldBe(Day);
        p.ShiftId.ShouldBeNull();
    }

    [Fact]
    public void Should_Reject_Seven_Rest_Days_Non_Monday_Anchor_And_Short_Cycle()
    {
        var all = new[] { DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday };
        Should.Throw<BusinessException>(() => WorkPattern.Weekly(Day, all)).Code.ShouldBe(AttendanceErrorCodes.WorkPatternInvalid);
        Should.Throw<BusinessException>(() => WorkPattern.AlternatingWeekly(Day, new[] { DayOfWeek.Sunday }, all, new DateOnly(2026, 3, 16))).Code.ShouldBe(AttendanceErrorCodes.WorkPatternInvalid);
        Should.Throw<BusinessException>(() => WorkPattern.AlternatingWeekly(Day, new[] { DayOfWeek.Sunday }, new[] { DayOfWeek.Sunday }, new DateOnly(2026, 3, 17))).Code.ShouldBe(AttendanceErrorCodes.WorkPatternInvalid);
        Should.Throw<BusinessException>(() => WorkPattern.Cycle(new Guid?[] { Day }, new DateOnly(2026, 3, 16))).Code.ShouldBe(AttendanceErrorCodes.WorkPatternInvalid);
    }

    [Fact]
    public void Rotation_Should_Switch_Shift_Every_N_Weeks_And_Rewind_Before_Anchor()
    {
        var p = TwoWeekRotation;
        p.ShiftIdOn(new DateOnly(2026, 6, 1)).ShouldBe(Day);      // 第 0 周
        p.ShiftIdOn(new DateOnly(2026, 6, 13)).ShouldBe(Day);     // 第 1 周周六
        p.ShiftIdOn(new DateOnly(2026, 6, 15)).ShouldBe(Night);   // 第 2 周
        p.ShiftIdOn(new DateOnly(2026, 6, 27)).ShouldBe(Night);   // 第 3 周周六
        p.ShiftIdOn(new DateOnly(2026, 6, 29)).ShouldBe(Day);     // 第 4 周
        p.ShiftIdOn(new DateOnly(2026, 5, 27)).ShouldBe(Night);   // 锚点前一周倒推
        p.ShiftIdOn(new DateOnly(2026, 6, 7)).ShouldBeNull();     // 周日休
        p.ShiftIdOn(new DateOnly(2026, 6, 21)).ShouldBeNull();    // 晚班块里的周日也休
    }

    [Fact]
    public void Rotation_Steps_Through_The_Sequence_From_The_Assignment_Anchor()
    {
        var p = TwoWeekRotation;
        var groupB = Anchor.AddDays(14);
        p.ShiftIdOn(new DateOnly(2026, 6, 3), groupB).ShouldBe(Night);
        p.ShiftIdOn(new DateOnly(2026, 6, 17), groupB).ShouldBe(Day);
        p.ShiftIdOn(new DateOnly(2026, 6, 3)).ShouldBe(Day);

        var weekly = WorkPattern.Rotation(new[] { Day, Night, Third }, new[] { DayOfWeek.Sunday }, 1, Anchor);
        new[] { 1, 8, 15, 22 }.Select(d => weekly.ShiftIdOn(new DateOnly(2026, 6, d))).ShouldBe(new Guid?[] { Day, Night, Third, Day });
    }

    [Theory]
    [InlineData(1, 2, 2, "RotationShiftsInvalid")]    // 只有一个班次
    [InlineData(2, 2, 1, "RotationShiftsInvalid")]    // 两个班次重复
    [InlineData(2, 0, 2, "RotationWeeksInvalid")]     // N = 0
    [InlineData(2, 27, 2, "RotationWeeksInvalid")]    // N 超上限
    [InlineData(2, 2, 2, "AnchorNotMonday", 2)]       // 锚点周二
    [InlineData(61, 2, 2, "RotationShiftsInvalid")]   // 超过序列长度上限
    public void Rotation_Should_Reject_Bad_Shifts_Weeks_And_Anchor(int shiftCount, int weeks, int distinct, string reason, int anchorDay = 1)
    {
        // distinct = 1 表示两个班次是同一个（重复）
        var shifts = shiftCount == 1 ? new[] { Day }
            : shiftCount == 61 ? Enumerable.Range(0, 61).Select(_ => Guid.NewGuid()).ToArray()
            : distinct == 1 ? new[] { Day, Day } : new[] { Day, Night };
        var ex = Should.Throw<BusinessException>(() => WorkPattern.Rotation(shifts, new[] { DayOfWeek.Sunday }, weeks, new DateOnly(2026, 6, anchorDay)));
        ex.Code.ShouldBe(AttendanceErrorCodes.WorkPatternInvalid);
        ex.Data["Reason"].ShouldBe(reason);
    }

    [Fact]
    public void WorkdayShiftIdOn_Returns_The_Block_Shift_On_A_Rotation_Rest_Day_And_Keeps_Other_Types_Unchanged()
    {
        TwoWeekRotation.WorkdayShiftIdOn(new DateOnly(2026, 6, 21)).ShouldBe(Night);                 // 晚班块里的周日
        TwoWeekRotation.WorkdayShiftIdOn(new DateOnly(2026, 6, 21), Anchor.AddDays(14)).ShouldBe(Day); // 乙组相位
        WorkPattern.Weekly(Day, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }).WorkdayShiftIdOn(new DateOnly(2026, 6, 6)).ShouldBe(Day);
        WorkPattern.AlternatingWeekly(Day, new[] { DayOfWeek.Sunday }, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }, new DateOnly(2026, 6, 1))
            .WorkdayShiftIdOn(new DateOnly(2026, 6, 13)).ShouldBe(Day); // 6/13 是大小周里的休息周周六，补班仍用 Day

        var cycle = WorkPattern.Cycle(new Guid?[] { null, Night, Day }, new DateOnly(2026, 4, 25));
        cycle.WorkdayShiftIdOn(new DateOnly(2026, 4, 25)).ShouldBe(Night);   // 当日项为空 → 首个非空项
        cycle.WorkdayShiftIdOn(new DateOnly(2026, 4, 27)).ShouldBe(Day);     // 当日项
    }

    [Fact]
    public void Weekly_With_Same_Shift_And_Rest_Days_Should_Be_Equal_Regardless_Of_Input_Order()
    {
        var a = WorkPattern.Weekly(Day, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday });
        var b = WorkPattern.Weekly(Day, new[] { DayOfWeek.Sunday, DayOfWeek.Saturday, DayOfWeek.Sunday });
        a.ShouldBe(b);
        a.ShouldNotBe(WorkPattern.AlternatingWeekly(Day, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }, Array.Empty<DayOfWeek>(), new DateOnly(2026, 3, 16)));
    }
}

using System;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

public class HalfDayTimeResolver_Tests
{
    private static readonly TimeSpan Split = TimeSpan.FromHours(12);

    private static UtcInterval? On(Shift shift, bool morning, bool afternoon, bool deductLunch = false, DayKind kind = DayKind.ScheduledWorkday)
    {
        var workShift = kind == DayKind.ScheduledWorkday ? shift : null;
        var (ws, we) = ScheduleGenerator.Window(Day, workShift, Tz, 4);
        var schedule = new EmployeeDaySchedule(Guid.NewGuid(), null, Emp, Day, new ScheduleDecision(kind, Guid.NewGuid(), workShift?.Id, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, ws, we));
        return HalfDayTimeResolver.On(schedule, shift, Split, Tz, morning, afternoon, null, deductLunch);
    }

    [Theory]
    [InlineData(false, true, "13:20", "17:30")]   // 下午从第二段上班算起，而不是从两段中点 12:35 算起
    [InlineData(true, false, "08:00", "11:50")]
    [InlineData(true, true, "08:00", "17:30")]
    public void Four_Punch_Shift_Halves_Stop_At_The_Segment_Gap(bool morning, bool afternoon, string start, string end)
    {
        On(FX4(), morning, afternoon).ShouldBe(new UtcInterval(Utc(start), Utc(end)));
    }

    [Theory]
    [InlineData(false, true, false, "12:00", "17:30")]   // 口径不扣午休时核算把午休算进下午，显示的时段要与「当天计」一致
    [InlineData(false, true, true, "13:30", "17:30")]
    [InlineData(true, false, true, "08:30", "12:00")]
    public void Fixed_Shift_Halves_Follow_The_Lunch_Deduction(bool morning, bool afternoon, bool deductLunch, string start, string end)
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "FX", "FX", new[] { new CheckInSegment(0, new TimeSpan(8, 30, 0), new TimeSpan(17, 30, 0)) }, 0, 0)
            .SetLunch(TimeSpan.FromHours(12), new TimeSpan(13, 30, 0));

        On(shift, morning, afternoon, deductLunch).ShouldBe(new UtcInterval(Utc(start), Utc(end)));
    }

    [Fact]
    public void Rest_Days_And_Free_Shifts_Have_No_Half_Day_Times()
    {
        On(FX4(), true, true, kind: DayKind.RestDay).ShouldBeNull();
        // 自由打卡的半天按次数折算，没有时段
        On(FREE(), true, true).ShouldBeNull();
    }
}

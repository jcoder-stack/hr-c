using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class DurationPolicy_Tests
{
    [Theory]
    [InlineData(100, 0, 30, RoundingMode.Up, 120)]
    [InlineData(100, 0, 30, RoundingMode.Nearest, 90)]
    [InlineData(100, 0, 30, RoundingMode.Down, 90)]
    [InlineData(105, 0, 30, RoundingMode.Nearest, 120)]
    [InlineData(100, 120, 30, RoundingMode.Up, 120)]
    [InlineData(130, 120, 30, RoundingMode.Up, 150)]
    [InlineData(0, 120, 30, RoundingMode.Up, 0)]
    [InlineData(480, 0, 30, RoundingMode.Down, 480)]
    [InlineData(100, 0, 1, RoundingMode.Up, 100)]
    [InlineData(100, 0, 0, RoundingMode.Up, 100)]
    [InlineData(90, 0, 30, RoundingMode.Up, 90)]
    [InlineData(90, 0, 30, RoundingMode.Nearest, 90)]
    [InlineData(90, 0, 30, RoundingMode.Down, 90)]
    [InlineData(15, 0, 30, RoundingMode.Down, 0)]
    [InlineData(15, 0, 30, RoundingMode.Nearest, 30)]
    [InlineData(100, 100, 30, RoundingMode.Nearest, 100)]
    public void Should_Round_Then_Apply_Minimum(int raw, int minimum, int rounding, RoundingMode mode, int expected)
        => new DurationPolicy(minimum, rounding, mode, true).Apply(raw).ShouldBe(expected);

    // 按天计量在自由打卡班上：半天是当天工时的一半，起步与分钟取整不再生效；被别的申请占掉的分钟从半天里扣，但不少于原始时长。
    // 有班段的班次传 0，半天由时间轴定，这里原样返回
    [Theory]
    [InlineData(60, 0, 480, 1, 240)]
    [InlineData(240, 0, 480, 1, 240)]
    [InlineData(241, 0, 480, 1, 480)]
    [InlineData(100, 200, 480, 1, 280)]
    [InlineData(0, 0, 480, 1, 0)]
    [InlineData(60, 0, 0, 1, 60)]
    [InlineData(60, 0, 480, 0, 60)]
    [InlineData(60, 0, 480, 2, 480)]
    public void Day_Unit_Rounds_Up_To_The_Configured_Minimum(int raw, int overlapped, int dayMinutes, int minimumHalfDays, int expected)
        => new DurationPolicy(60, 30, RoundingMode.Up, true, HalfDayUnit: true, MinimumHalfDays: minimumHalfDays).Apply(raw, overlapped, dayMinutes).ShouldBe(expected);
}

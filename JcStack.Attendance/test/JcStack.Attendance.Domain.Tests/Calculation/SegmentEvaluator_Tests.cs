using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class SegmentEvaluator_Tests
{
    [Theory]
    // 容忍内：不记迟到/早退，不折旷工
    [InlineData(5, 10, 30, 15, 480, 0, 0, false)]
    // 超容忍、在宽限内：只记分钟数，不折旷工
    [InlineData(20, 10, 30, 15, 480, 20, 0, true)]
    // 超宽限：不再记分钟数，按步长向上取整折成旷工
    [InlineData(40, 10, 30, 15, 480, 0, 45, false)]
    // grace 等于 tolerance 时中间档为空：一超出容忍就直接折旷工
    [InlineData(11, 10, 10, 15, 480, 0, 15, false)]
    // step 为 null：即使超过宽限也永不折算，只记分钟数
    [InlineData(50, 10, 30, null, 480, 50, 0, true)]
    // 折算结果按段分钟数封顶
    [InlineData(500, 10, 30, 15, 100, 0, 100, false)]
    public void Band_Applies_The_Three_Tier_Rule(int delta, int tolerance, int? grace, int? step, int segMinutes, int expectedRecorded, int expectedAbsent, bool expectedFlag)
    {
        var (recorded, absent, flag) = SegmentEvaluator.Band(delta, tolerance, grace, step, segMinutes);
        recorded.ShouldBe(expectedRecorded);
        absent.ShouldBe(expectedAbsent);
        flag.ShouldBe(expectedFlag);
    }
}

using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class OvertimeThreeWayClassifier_Tests
{
    [Theory]
    // 没申请的天不论文员与系统怎样都归「无申请」
    [InlineData(120, null, 120, OvertimeThreeWay.Unrequested)]
    [InlineData(null, null, 90, OvertimeThreeWay.Unrequested)]
    [InlineData(150, 150, 150, OvertimeThreeWay.Agreed)]
    [InlineData(null, 120, 120, OvertimeThreeWay.Agreed)]
    // 两方一致，指出不同的一方
    [InlineData(180, 120, 180, OvertimeThreeWay.RequestDiffers)]
    [InlineData(120, 150, 150, OvertimeThreeWay.ClerkDiffers)]
    [InlineData(180, 180, 90, OvertimeThreeWay.SystemDiffers)]
    // 涉及文员的比到 0.1 小时：文员 2.0 与申请 121 分钟视为一致
    [InlineData(120, 121, 90, OvertimeThreeWay.SystemDiffers)]
    // 申请与系统按分钟比：差 1 分钟即不一致，文员又与两边都不同
    [InlineData(90, 150, 120, OvertimeThreeWay.AllDiffer)]
    // 没有文员表、申请与系统不同：没有多数
    [InlineData(null, 150, 120, OvertimeThreeWay.AllDiffer)]
    public void Names_the_odd_one_out_when_two_sources_agree(int? clerk, int? requested, int system, OvertimeThreeWay expected)
    {
        OvertimeThreeWayClassifier.Classify(clerk, requested, system).ShouldBe(expected);
    }
}

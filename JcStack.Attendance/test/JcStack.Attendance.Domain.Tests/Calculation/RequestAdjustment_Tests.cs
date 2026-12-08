using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class RequestAdjustment_Tests
{
    public static TheoryData<int, int, int, int, int?, bool, RequestAdjustmentReason[], int?, int?> Adjustments => new()
    {
        { 65, 90, 0, 30, null, false, new[] { RequestAdjustmentReason.Rounding }, null, 30 },
        { 30, 60, 60, 1, null, false, new[] { RequestAdjustmentReason.Minimum }, 60, null },
        { 20, 60, 60, 30, null, false, new[] { RequestAdjustmentReason.Rounding, RequestAdjustmentReason.Minimum }, 60, 30 },
        { 30, 45, 60, 1, null, false, new[] { RequestAdjustmentReason.Minimum, RequestAdjustmentReason.MinimumLimited }, 60, null },
        // 相连请假的非首张与跨天单核算时不起步：采用时长只比原始多出取整那一截，不能写成起步
        { 65, 90, 60, 30, null, false, new[] { RequestAdjustmentReason.Rounding }, null, 30 },
        // 口径改过：现行口径解释不了这个差
        { 45, 60, 0, 15, null, false, new[] { RequestAdjustmentReason.Unexplained }, null, null },
        // 相连的两张假合起来 50 分钟，补到 1 小时：补的 10 分钟记在起步那张上，原因是合算起步，不是空余时间不够
        { 30, 40, 60, 0, 50, false, new[] { RequestAdjustmentReason.ContiguousMinimum }, 60, null },
        // 整串该补 10 分钟，当天只空出 5 分钟：合算起步之外，仍要说明受空余时间限制
        { 30, 35, 60, 0, 50, false, new[] { RequestAdjustmentReason.ContiguousMinimum, RequestAdjustmentReason.MinimumLimited }, 60, null },
        // 零碎时刻按实际计入、数字没变：照样要列出，原因只有零碎一条
        { 59, 59, 0, 0, null, true, new[] { RequestAdjustmentReason.FragmentedTime }, null, null },
    };

    [Theory]
    [MemberData(nameof(Adjustments))]
    public void Explain_Names_The_Policy_Steps_That_Account_For_The_Difference(int raw, int effective, int minimum, int rounding, int? chainMinutes, bool fragmented,
        RequestAdjustmentReason[] reasons, int? shownMinimum, int? shownRounding)
    {
        var r = RequestAdjustment.Explain(raw, effective, new DurationPolicy(minimum, rounding, RoundingMode.Up, true), chainMinutes, fragmented)!;

        r.Reasons.ShouldBe(reasons);
        (r.MinimumMinutes, r.RoundingMinutes).ShouldBe((shownMinimum, shownRounding));
    }

    [Fact]
    public void Explain_Unconfigured()
    {
        var r = RequestAdjustment.Explain(30, 60, null)!;

        r.Reasons.ShouldBe(new[] { RequestAdjustmentReason.Unconfigured });
        (r.MinimumMinutes, r.RoundingMinutes, r.RoundingMode).ShouldBe(((int?)null, (int?)null, (RoundingMode?)null));
    }

    [Fact]
    public void Explain_Equal_And_Not_Fragmented_Returns_Null()
    {
        RequestAdjustment.Explain(60, 60, new DurationPolicy(60, 30, RoundingMode.Up, true)).ShouldBeNull();
        RequestAdjustment.Explain(59, 59, new DurationPolicy(0, 0, RoundingMode.Up, true), fragmentedTime: false).ShouldBeNull();
    }

}

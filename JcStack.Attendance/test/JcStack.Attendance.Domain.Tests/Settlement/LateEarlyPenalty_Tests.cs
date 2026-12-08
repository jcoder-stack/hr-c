using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class LateEarlyPenalty_Tests
{
    private static readonly LateEarlyPenalty Ladder = new(60, 0.5m, 240, 1m);
    private static readonly LateEarlyPenalty FirstTierOnly = new(60, 0.5m, null, null);

    [Theory]
    [InlineData(60, 0, 20, 0)]      // 恰好等于第一档门槛不折
    [InlineData(61, 0, 20, 0.5)]
    [InlineData(240, 0, 20, 0.5)]   // 恰好等于第二档门槛仍是第一档
    [InlineData(241, 0, 20, 1)]
    [InlineData(200, 50, 20, 1)]    // 迟到与早退合计
    [InlineData(241, 0, 0.7, 0.7)]  // 折的天数不超过实际出勤
    public void Converts_By_The_Tier_The_Accumulated_Minutes_Fall_In(int late, int early, double actual, double expected)
        => Ladder.DaysFor(late, early, (decimal)actual).ShouldBe((decimal)expected);

    [Fact]
    public void Without_A_Second_Tier_Any_Excess_Converts_The_First_Tier_Days()
        => FirstTierOnly.DaysFor(500, 0, 20m).ShouldBe(0.5m);

    [Theory]
    [InlineData(null, 0.5, false)]
    [InlineData(60, null, false)]
    [InlineData(60, 0.5, true)]
    public void Rule_Exists_Only_When_The_First_Tier_Is_Set(int? threshold, double? days, bool exists)
        => (LateEarlyPenalty.From(threshold, (decimal?)days, 240, 1m) is not null).ShouldBe(exists);
}

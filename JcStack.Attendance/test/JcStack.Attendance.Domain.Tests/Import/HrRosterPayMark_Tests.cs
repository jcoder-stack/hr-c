using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class HrRosterPayMark_Tests
{
    [Theory]
    [InlineData("x", null, null, null, PayMarkState.Marked, PayType.Monthly)]
    [InlineData(null, "x", null, null, PayMarkState.Marked, PayType.GeneralHourly)]
    [InlineData(null, null, "x", null, PayMarkState.Marked, PayType.Hourly)]
    [InlineData(null, null, null, "x", PayMarkState.Marked, PayType.Piece)]
    [InlineData(null, null, null, null, PayMarkState.Unmarked, null)]
    [InlineData("x", null, "y", null, PayMarkState.Ambiguous, null)]
    public void Resolve(string? m, string? g, string? h, string? p, PayMarkState state, PayType? value)
    {
        var mark = HrRosterPayMark.Resolve(m, g, h, p);
        mark.State.ShouldBe(state);
        mark.Value.ShouldBe(value);
    }
}

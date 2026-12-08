using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class HolidayLabel_Tests
{
    [Theory]
    [InlineData(new[] { "中秋节（休）", "中秋节（休）", null }, "中秋节（休）")]
    [InlineData(new[] { "中秋节（休）", "国庆节（休）" }, null)]
    [InlineData(new string?[] { null, null }, null)]
    public void HolidayLabel_only_when_one_name(string?[] names, string? expected)
        => HolidayLabel.Resolve(names).ShouldBe(expected);
}

using Shouldly;
using Xunit;

namespace JcStack.Attendance.Directory;

public class PersonName_Tests
{
    [Theory]
    [InlineData("王小明（已离职）", "wxm", "王小明")]
    [InlineData("钱小二（IT）", "qxe", "钱小二")]
    [InlineData("张三(质量部)(外包)", "zs", "张三")]
    [InlineData("  李四 ", "ls", "李四")]
    public void Strips_Brackets_And_Whitespace(string raw, string account, string expected)
        => PersonName.Normalize(raw, account).ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("（已离职）")]
    [InlineData("wangwu")]
    public void Returns_Null_When_There_Is_No_Real_Name(string? raw)
        => PersonName.Normalize(raw, "wangwu").ShouldBeNull();
}

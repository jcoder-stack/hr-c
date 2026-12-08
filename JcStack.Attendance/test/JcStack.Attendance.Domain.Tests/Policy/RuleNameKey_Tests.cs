using Shouldly;
using Xunit;

namespace JcStack.Attendance.Policy;

public class RuleNameKey_Tests
{
    [Theory]
    [InlineData("考勤组6（职能考勤9点）（二）", "考勤组6")]
    [InlineData("考勤组6(职能考勤9点)(三四)", "考勤组6")]
    [InlineData("考勤组7（职能考勤8点半）（三）", "考勤组7")]
    [InlineData("产品A质量中班（临时）", "产品A质量中班")]
    [InlineData(" 大小周考勤 ", "大小周考勤")]
    [InlineData("考勤组6（职能（9点）考勤）", "考勤组6")]
    [InlineData("考勤组 6（职能)", "考勤组6")]
    public void Normalize_strips_parentheses(string raw, string key) => RuleNameKey.Normalize(raw).ShouldBe(key);

    [Theory]
    [InlineData("考勤组6（职能考勤9点）", true)]
    [InlineData("考勤组6(二)", true)]
    [InlineData("考勤组6", false)]
    public void Name_with_parentheses_is_exact(string name, bool exact) => RuleNameKey.IsExact(name).ShouldBe(exact);
}

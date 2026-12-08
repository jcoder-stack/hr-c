using System.Linq;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Sync;

public class ApprovalFieldMapTests
{
    [Fact]
    public void Parse_treats_blank_and_missing_keys_as_no_mapping_and_cleans_ids()
    {
        ApprovalFieldMap.Parse(null).ShouldBe(ApprovalFieldMap.Empty);
        ApprovalFieldMap.Parse("  ").ShouldBe(ApprovalFieldMap.Empty);

        var map = ApprovalFieldMap.Parse("""{"leaveReason":[" Text-1 ","","Text-1","Text-2"],"outingLocation":["Text-3"]}""");
        map.LeaveReason.ShouldBe(["Text-1", "Text-2"]);
        map.OutingLocation.ShouldBe(["Text-3"]);
        map.LeaveCategory.ShouldBeEmpty();
        map.MakeupReason.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"leaveReason":"Text-1"}""")]
    [InlineData("""{"leaveReason":["a","b","c","d","e","f"]}""")]
    [InlineData("""{"tripDestination":["x1234567890123456789012345678901234567890123456789012345678901234"]}""")]
    public void Parse_rejects_malformed_or_oversized_settings(string json)
    {
        Should.Throw<BusinessException>(() => ApprovalFieldMap.Parse(json))
            .Code.ShouldBe(AttendanceErrorCodes.WeComApprovalFieldsInvalid);
    }

    [Fact]
    public void Normalize_applies_the_same_limits_as_parse()
    {
        Should.Throw<BusinessException>(() => ApprovalFieldMap.Normalize(
                [], [], [], [], [], [], Enumerable.Range(0, 6).Select(i => $"Text-{i}").ToList()))
            .Code.ShouldBe(AttendanceErrorCodes.WeComApprovalFieldsInvalid);

        ApprovalFieldMap.Normalize([" a "], null, [], [], [], [], [])
            .Serialize().ShouldContain("\"leaveReason\":[\"a\"]");
    }
}

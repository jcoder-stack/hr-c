using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class WeComTagFormat_Tests
{
    [Fact]
    public void Should_Skip_The_Guide_Split_Tag_Cells_And_Fail_Incomplete_Rows()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("tag.xlsx"));
        var result = new WeComTagFormat().Parse(new MiniExcelWeComFileReader(), stream);

        result.Rows.Where(r => r.Id == "u002").Select(r => r.TagName).ShouldBe(new[] { "考勤组A", "考勤组B" });
        result.Rows.Count(r => r.Type == TagMemberType.Employee).ShouldBe(4);
        result.Rows.Single(r => r.Type == TagMemberType.Department).Id.ShouldBe("7");
        result.Errors.Select(e => e.Message).ShouldBe(new[] { "ID 为空", "标签为空", "类型无法识别：标签组" });
    }
}

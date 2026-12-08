using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Directory;

public class DepartmentPathText_Tests
{
    [Theory]
    [MemberData(nameof(FormatCases))]
    public void Format_Drops_Leading_Company_Segment_Only_When_More_Than_One_Segment(string[] path, string expected)
        => DepartmentPathText.Format(path).ShouldBe(expected);

    public static IEnumerable<object[]> FormatCases()
    {
        yield return new object[] { new[] { "某某科技有限公司", "中心A", "部门B" }, "中心A/部门B" };
        yield return new object[] { new[] { "运营中心", "行政部" }, "运营中心/行政部" };
        yield return new object[] { new[] { "某某科技有限公司" }, "某某科技有限公司" };
    }

    [Fact]
    public void Join_Formats_Each_Path_And_Separates_With_Chinese_Semicolon()
    {
        var paths = new List<IReadOnlyList<string>>
        {
            new[] { "公司", "A" },
            new[] { "公司", "B", "C" }
        };

        DepartmentPathText.Join(paths).ShouldBe("A；B/C");
    }

    [Fact]
    public void Join_Truncates_To_Whole_Paths_And_Appends_Total_Count_When_Over_The_Limit()
    {
        var paths = Enumerable.Range(0, 10)
            .Select(i => (IReadOnlyList<string>)new[] { new string((char)('A' + i), 30), new string((char)('a' + i), 29) })
            .ToList();

        var result = DepartmentPathText.Join(paths, maxLength: 200);

        result.ShouldNotBeNull();
        result!.Length.ShouldBeLessThanOrEqualTo(200);
        result.ShouldEndWith("等 10 个");
        // 保留的部分不能在某条路径中间截断：去掉后缀后剩下的必须是若干条完整路径的拼接
        var withoutSuffix = result[..^"；等 10 个".Length];
        var formattedPaths = paths.Select(p => string.Join("/", p));
        string.Join("；", formattedPaths.Take(withoutSuffix.Length == 0 ? 0 : withoutSuffix.Split('；').Length)).ShouldBe(withoutSuffix);
    }
}

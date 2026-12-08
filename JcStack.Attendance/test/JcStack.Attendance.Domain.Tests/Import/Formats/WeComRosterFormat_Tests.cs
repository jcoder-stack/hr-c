using System;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class WeComRosterFormat_Tests
{
    private static RosterParseResult Parse()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("roster.xlsx"));
        return new WeComRosterFormat().Parse(new MiniExcelWeComFileReader(), stream);
    }

    [Fact]
    public void Should_Read_The_Second_Header_Row_And_Keep_The_Full_Path()
    {
        var result = Parse();

        result.Rows.Select(r => r.Account).ShouldBe(new[] { "u001", "u002", "u003", "u004" });
        var first = result.Rows[0];
        first.Name.ShouldBe("张一");
        first.DepartmentPath.ShouldBe("测试公司/中心A/部门B/组C");
        first.Title.ShouldBe("测试工程师");
        first.HireDate.ShouldBe(new DateOnly(2025, 3, 1));
        result.Rows.Single(r => r.Account == "u003").HireDate.ShouldBeNull();
        result.Rows.Single(r => r.Account == "u004").Title.ShouldBeNull();
    }

    [Fact]
    public void Should_Fail_Rows_Without_Account_Or_With_An_Unreadable_Hire_Date()
    {
        var result = Parse();

        result.Errors.Count.ShouldBe(2);
        result.Errors.Single(e => e.EmployeeExternalId == "u005").Message.ShouldContain("入职日期");
        result.Errors.Single(e => e.EmployeeExternalId == null).Message.ShouldContain("帐号为空");
    }
}

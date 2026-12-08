using System;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class WeComTerminationFormat_Tests
{
    [Fact]
    public void Should_Parse_Every_Record_And_Fail_Unreadable_Dates()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("termination.xlsx"));
        var result = new WeComTerminationFormat().Parse(new MiniExcelWeComFileReader(), stream);

        result.Rows.Count(r => r.Account == "u002").ShouldBe(2);
        result.Rows.First().LeaveDate.ShouldBe(new DateOnly(2026, 8, 27));
        result.Errors.ShouldHaveSingleItem().EmployeeExternalId.ShouldBe("u006");
    }
}

using System;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class WeComOutingFormat_Tests
{
    [Fact]
    public void Should_Parse_Minute_Ranges_And_Reject_End_Before_Start()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("outing.xlsx"));
        var result = new WeComOutingFormat().Parse(new MiniExcelWeComFileReader(), stream);

        result.Rows.Count.ShouldBe(2);
        result.Errors.ShouldHaveSingleItem().ExternalRecordId.ShouldBe("202608020003");
        var ok = result.Rows.Single(r => r.Head.ExternalRecordId == "202608020001");
        ok.StartLocal.ShouldBe(new DateTime(2026, 8, 7, 13, 30, 0));
        ok.EndLocal.ShouldBe(new DateTime(2026, 8, 7, 17, 30, 0));
        ok.Location.ShouldBe("客户现场");
        ok.StatedDuration.ShouldBe(4m);
    }
}

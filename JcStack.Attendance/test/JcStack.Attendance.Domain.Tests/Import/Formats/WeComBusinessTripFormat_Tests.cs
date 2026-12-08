using System;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class WeComBusinessTripFormat_Tests
{
    [Fact]
    public void Should_Parse_HalfDay_Only_And_Reject_Clock_Format()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("business-trip.xlsx"));
        var result = new WeComBusinessTripFormat().Parse(new MiniExcelWeComFileReader(), stream);

        result.Rows.Count.ShouldBe(2);
        result.Errors.ShouldHaveSingleItem().ExternalRecordId.ShouldBe("202608030002");
        var ok = result.Rows.Single(r => r.Head.ExternalRecordId == "202608030001");
        ok.DateFrom.ShouldBe(new DateOnly(2026, 8, 13)); ok.StartPart.ShouldBe(DayPart.Morning);
        ok.DateTo.ShouldBe(new DateOnly(2026, 8, 14)); ok.EndPart.ShouldBe(DayPart.Afternoon);
        ok.Destination.ShouldBe("上海");
        ok.StatedDuration.ShouldBe(2m); ok.StatedUnit.ShouldBe(DurationUnit.Days);
    }
}

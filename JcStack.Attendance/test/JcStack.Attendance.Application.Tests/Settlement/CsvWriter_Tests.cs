using System;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class CsvWriter_Tests
{
    [Fact]
    public void Should_Write_Bom_Escape_Quotes_And_Neutralize_Formulas()
    {
        var bytes = CsvWriter.Write(new[] { "a", "b" }, new[] { new object?[] { "=SUM(A1)", "x,\"y\"" }, new object?[] { "+1", null }, new object?[] { "-2", "@cmd" }, new object?[] { 1.5m, new DateOnly(2026, 1, 5) } });
        bytes[..3].ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF });
        var text = System.Text.Encoding.UTF8.GetString(bytes[3..]);
        text.ShouldBe("a,b\r\n\"'=SUM(A1)\",\"x,\"\"y\"\"\"\r\n\"'+1\",\r\n\"'-2\",\"'@cmd\"\r\n1.5,2026-01-05\r\n");
    }
}

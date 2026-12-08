using System;
using JcStack.Attendance.Import.Formats;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

/// <summary>加班申请明细的开始 / 结束时间只认单元格里的时刻：Excel 的时间单元格读出来可能是文本、带日期的时间或一天的小数。</summary>
public class OvertimeRequestFormat_Tests
{
    [Theory]
    [InlineData("18:00", "18:00")]
    [InlineData("8：00", "08:00")]
    [InlineData("19:59:59", "20:00")]
    [InlineData("1899/12/30 19:59:59", "20:00")]
    [InlineData("0.75", "18:00")]
    [InlineData("0.833333", "20:00")]
    public void Time_cells_read_as_the_nearest_minute(string cell, string expected)
    {
        OvertimeRequestFormat.TryParseTimeOfDay(cell, out var time).ShouldBeTrue();
        time.ShouldBe(TimeSpan.Parse(expected));
    }

    [Theory]
    [InlineData("下班后")]
    [InlineData("25:00")]
    [InlineData("1.5")]
    [InlineData(null)]
    public void Anything_else_is_not_a_time(string? cell)
    {
        OvertimeRequestFormat.TryParseTimeOfDay(cell, out _).ShouldBeFalse();
    }
}

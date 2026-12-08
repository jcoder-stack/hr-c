using System;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class ScheduleBatchScope_Tests
{
    private static readonly DateOnly Today = new(2026, 11, 30);

    [Theory]
    // 过去的一段照原样重算
    [InlineData("2026-11-07", "2026-11-08", "2026-11-07", "2026-11-08")]
    // 跨过今天的只算到今天，后面的日子到时候照新排班算
    [InlineData("2026-11-28", "2026-12-06", "2026-11-28", "2026-11-30")]
    // 无止期的分配算到今天
    [InlineData("2026-11-01", null, "2026-11-01", "2026-11-30")]
    // 全在今天之后：不入队
    [InlineData("2026-12-05", "2026-12-06", null, null)]
    public void Recalculates_Only_Days_Up_To_Today(string from, string? to, string? expectedFrom, string? expectedTo)
    {
        var scope = new ScheduleBatchScope(new[] { Guid.NewGuid() }, DateOnly.Parse(from), to == null ? null : DateOnly.Parse(to));

        var range = scope.RecalculationRange(Today);

        if (expectedFrom == null) range.ShouldBeNull();
        else range.ShouldBe((DateOnly.Parse(expectedFrom), DateOnly.Parse(expectedTo!)));
    }

    [Fact]
    public void Looks_Back_No_Further_Than_Schedule_Generation_Allows()
    {
        var scope = new ScheduleBatchScope(new[] { Guid.NewGuid() }, Today.AddDays(-AttendanceConsts.MaxScheduleRangeDays - 30), null);

        scope.RecalculationRange(Today)!.Value.From.ShouldBe(Today.AddDays(-AttendanceConsts.MaxScheduleRangeDays));
    }
}

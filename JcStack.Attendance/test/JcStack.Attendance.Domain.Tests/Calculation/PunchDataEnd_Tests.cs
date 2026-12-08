using System;
using JcStack.Attendance.Import;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class PunchDataEnd_Tests
{
    [Theory]
    [InlineData("2026-10-25", null, "2026-10-25")]
    [InlineData("2026-10-25", "2026-11-05", "2026-11-05")]
    [InlineData("2026-11-01", "2026-10-25", "2026-11-01")]
    [InlineData(null, "2026-11-05", "2026-11-05")]
    [InlineData(null, null, null)]
    public void Effective_End_Is_The_Later_Of_Whole_And_Own(string? whole, string? own, string? expected)
        => PunchDataEnd.Effective(Parse(whole), Parse(own)).ShouldBe(Parse(expected));

    private static DateOnly? Parse(string? s) => s == null ? null : DateOnly.Parse(s);
}

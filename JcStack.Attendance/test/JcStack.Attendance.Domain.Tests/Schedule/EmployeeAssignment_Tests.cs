using System;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class EmployeeAssignment_Tests
{
    private static EmployeeAssignment New(string from, string? to) => new(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(),
        DateOnly.Parse(from), to == null ? null : DateOnly.Parse(to), AssignmentSource.DepartmentRule, Guid.NewGuid());

    // 已早于关闭日失效的不能被延长：09-13~09-14 关到 09-15 若被延长，会撞上紧接其后 09-15 开始的那条，触发不重叠约束
    [Theory]
    [InlineData("2026-09-13", null, "2026-09-15", "2026-09-13", "2026-09-15")]
    [InlineData("2026-09-13", "2026-09-14", "2026-09-15", "2026-09-13", "2026-09-14")]
    [InlineData("2026-09-13", null, "2026-09-01", "2026-09-13", "2026-09-13")]
    public void Closing_Sets_The_Last_Day_Without_Extending_Or_Inverting_The_Range(string from, string? to, string closeOn, string expectedFrom, string expectedTo)
    {
        var a = New(from, to).Close(DateOnly.Parse(closeOn));
        a.EffectiveDate.ShouldBe(DateOnly.Parse(expectedFrom));
        a.ExpiryDate.ShouldBe(DateOnly.Parse(expectedTo));
    }
}

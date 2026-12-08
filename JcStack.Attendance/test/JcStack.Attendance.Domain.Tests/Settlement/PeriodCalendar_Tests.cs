using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class PeriodCalendar_Tests
{
    [Theory]
    [InlineData(1, "2026-08-15", "2026-08", "2026-08-01", "2026-08-31")]
    [InlineData(26, "2026-08-15", "2026-08", "2026-07-26", "2026-08-25")]
    [InlineData(26, "2026-08-26", "2026-09", "2026-08-26", "2026-09-25")]
    [InlineData(28, "2026-02-10", "2026-02", "2026-01-28", "2026-02-27")]
    [InlineData(26, "2026-12-30", "2027-01", "2026-12-26", "2027-01-25")]
    [InlineData(1, "2026-02-28", "2026-02", "2026-02-01", "2026-02-28")]
    public void Should_Derive_Period_From_Start_Day(int startDay, string date, string code, string from, string to)
    {
        var p = PeriodCalendar.Derive(DateOnly.Parse(date), startDay);
        p.Code.ShouldBe(code); p.From.ShouldBe(DateOnly.Parse(from)); p.To.ShouldBe(DateOnly.Parse(to));
    }

    [Fact]
    public void Should_Chain_Next_Period_Without_Gap()
    {
        var p = PeriodCalendar.Derive(new DateOnly(2026, 1, 30), 28);
        var n = PeriodCalendar.Next(p, 28);
        n.From.ShouldBe(p.To.AddDays(1)); n.Code.ShouldBe("2026-03"); n.To.ShouldBe(new DateOnly(2026, 3, 27));
    }

    [Fact]
    public void Should_Reject_Malformed_Code()
    {
        PeriodCalendar.Parse("2026-08").ShouldBe((2026, 8));
        Should.Throw<BusinessException>(() => PeriodCalendar.Parse("202608")).Code.ShouldBe(AttendanceErrorCodes.PeriodNotFound);
    }
}

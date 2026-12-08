using System;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Timing;

public class LocalTime_Tests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    [Fact]
    public void Dst_Gap_Local_Time_Advances_To_The_Next_Valid_Instant()
    {
        // 2026-03-29 柏林春进：02:00 直接跳到 03:00，02:30 不存在，应前推到 03:00（CEST，UTC+2）
        var local = new DateTime(2026, 3, 29, 2, 30, 0);
        LocalTime.ToUtc(local, Berlin).ShouldBe(new DateTime(2026, 3, 29, 1, 0, 0, DateTimeKind.Utc));
    }
}

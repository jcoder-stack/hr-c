using System;
using System.Collections.Generic;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class MakeupCutoffLookup_Tests
{
    private static readonly TimeZoneInfo ShanghaiTz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    [Fact]
    public void Should_Return_Null_When_Acceptance_Days_Is_Not_Set()
    {
        var lookup = new MakeupCutoffLookup(Array.Empty<PeriodRange>(), 1, null, ShanghaiTz);
        lookup.IsEnabled.ShouldBeFalse();
        lookup.CutoffUtcFor(new DateOnly(2026, 8, 15)).ShouldBeNull();
    }

    [Fact]
    public void Should_Compute_Cutoff_From_Built_Period_When_Date_Falls_Inside_It()
    {
        var periods = new List<PeriodRange> { new("2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31)) };
        var lookup = new MakeupCutoffLookup(periods, 1, 3, ShanghaiTz);

        lookup.IsEnabled.ShouldBeTrue();
        // 周期 8/1~8/31 结束后 3 天，即 9/4 当地零点
        lookup.CutoffUtcFor(new DateOnly(2026, 8, 15)).ShouldBe(new DateTime(2026, 9, 3, 16, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void Should_Derive_Period_When_Date_Falls_Outside_Built_Periods()
    {
        // 起始日改过后已建周期可能被截短，落不进任何已建周期时按起始日派生：9/10 属 8/26~9/25
        var lookup = new MakeupCutoffLookup(Array.Empty<PeriodRange>(), 26, 2, ShanghaiTz);

        var cutoff = lookup.CutoffUtcFor(new DateOnly(2026, 9, 10));

        var expectedLocalMidnight = new DateTime(2026, 9, 28, 0, 0, 0, DateTimeKind.Unspecified);
        cutoff.ShouldBe(TimeZoneInfo.ConvertTimeToUtc(expectedLocalMidnight, ShanghaiTz));
    }
}

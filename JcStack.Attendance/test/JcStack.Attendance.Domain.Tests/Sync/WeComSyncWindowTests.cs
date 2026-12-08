using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComSyncWindowTests
{
    private static readonly TimeZoneInfo Shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    private static DateTime Utc(int month, int day, int hour = 0) => new(2026, month, day, hour, 0, 0, DateTimeKind.Utc);

    [Theory]
    // 只同步当月
    [InlineData("2026-10-01", "2026-10-31", 0, "2026-10-01", "2026-10-31")]
    // 前后各 1 个月，跨年
    [InlineData("2026-01-01", "2026-01-31", 1, "2025-12-01", "2026-02-28")]
    [InlineData("2026-12-01", "2026-12-31", 1, "2026-11-01", "2027-01-31")]
    // 周期不从 1 号开始：两头仍取整月
    [InlineData("2026-10-16", "2026-11-15", 0, "2026-10-01", "2026-11-30")]
    [InlineData("2026-10-16", "2026-11-15", 1, "2026-09-01", "2026-12-31")]
    // 月底加减月份不能把月底算短：10-31 往后 1 个月仍要到 11-30
    [InlineData("2026-10-31", "2026-10-31", 1, "2026-09-01", "2026-11-30")]
    public void Period_approval_range_is_whole_months_around_the_period(string periodFrom, string periodTo, int months, string from, string to)
    {
        var window = WeComSyncWindow.ForPeriodApprovals(DateOnly.Parse(periodFrom), DateOnly.Parse(periodTo), months, null, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc), Shanghai);

        (window.From, window.To).ShouldBe((DateOnly.Parse(from), DateOnly.Parse(to)));
        // 上海零点是前一天 16:00Z
        window.ListFromUtc.ShouldBe(DateOnly.Parse(from).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-8));
        window.ListToUtc.ShouldBe(DateOnly.Parse(to).AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-8));
    }

    [Fact]
    public void Period_approval_list_stops_at_now_but_the_written_range_does_not()
    {
        var now = Utc(11, 6, 3);

        var window = WeComSyncWindow.ForPeriodApprovals(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), 1, null, now, Shanghai);

        window.ListToUtc.ShouldBe(now);
        window.To.ShouldBe(new DateOnly(2026, 11, 30));
    }

    [Theory]
    // 范围起点比开始同步日往前 31 天还早：列表从后者起，写入范围不变
    [InlineData(12, "2026-09-01", "2026-08-01", "2024-10-01")]
    // 范围起点更晚：从范围起点列
    [InlineData(1, "2025-10-01", "2025-09-01", "2025-09-01")]
    public void Period_approval_list_does_not_reach_further_than_a_window_before_the_sync_start(int months, string syncFrom, string listFrom, string from)
    {
        var window = WeComSyncWindow.ForPeriodApprovals(new DateOnly(2025, 10, 1), new DateOnly(2025, 10, 31), months, DateOnly.Parse(syncFrom), new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc), Shanghai);

        window.From.ShouldBe(DateOnly.Parse(from));
        window.ListFromUtc.ShouldBe(DateOnly.Parse(listFrom).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-8));
    }

    [Theory]
    // 落在相邻周期
    [InlineData("2026-09-28", "2026-09-29", "2026-09")]
    // 跨两个周期：正在看的周期不用提示
    [InlineData("2026-09-28", "2026-10-02", "2026-09")]
    // 只在正在看的周期内
    [InlineData("2026-10-05", "2026-10-06", null)]
    // 已封账的周期
    [InlineData("2026-08-05", "2026-08-06", null)]
    // 还没开始的周期
    [InlineData("2026-12-05", "2026-12-06", null)]
    public void Other_periods_changed_names_the_open_started_neighbours(string from, string to, string? expected)
    {
        var closed = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        closed.Close(null, new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc), 480);
        var periods = new[]
        {
            closed,
            new AttendancePeriod(Guid.NewGuid(), null, "2026-09", new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30)),
            new AttendancePeriod(Guid.NewGuid(), null, "2026-10", new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)),
            new AttendancePeriod(Guid.NewGuid(), null, "2026-12", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31))
        };

        var result = WeComSyncWindow.OtherPeriodsChanged(periods, new[] { (DateOnly.Parse(from), DateOnly.Parse(to)) },
            (new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)), today: new DateOnly(2026, 11, 6));

        result.Select(p => p.Code).ShouldBe(expected is null ? Array.Empty<string>() : new[] { expected });
    }

    [Theory]
    // 恰好 30 天：一段
    [InlineData(1, 1, 1, 31, new[] { 30 })]
    // 31 天：30 + 1
    [InlineData(1, 1, 2, 1, new[] { 30, 1 })]
    // 跨月 44 天：30 + 14
    [InlineData(1, 20, 3, 5, new[] { 30, 14 })]
    public void Split_cuts_the_window_into_segments_of_at_most_max_days(int fromMonth, int fromDay, int toMonth, int toDay, int[] segmentDays)
    {
        var from = Utc(fromMonth, fromDay);
        var to = Utc(toMonth, toDay);

        var segments = WeComSyncWindow.Split(from, to, 30);

        segments.Select(s => (int)(s.ToUtc - s.FromUtc).TotalDays).ShouldBe(segmentDays);
        segments[0].FromUtc.ShouldBe(from);
        segments[^1].ToUtc.ShouldBe(to);
        segments.Zip(segments.Skip(1)).ShouldAllBe(p => p.First.ToUtc == p.Second.FromUtc);
    }

    [Fact]
    public void Split_of_an_empty_window_has_no_segments()
    {
        WeComSyncWindow.Split(Utc(1, 2), Utc(1, 2), 30).ShouldBeEmpty();
        WeComSyncWindow.Split(Utc(1, 3), Utc(1, 2), 30).ShouldBeEmpty();
    }

    private static readonly DateOnly SyncFrom = new(2026, 10, 1);
    // 上海 10-01 零点
    private static readonly DateTime SyncFromUtc = Utc(9, 30, 16);

    [Fact]
    public void Punch_window_starts_one_day_before_the_watermark()
        => WeComSyncWindow.PunchFrom(Utc(10, 11, 2), SyncFrom, null, Shanghai).ShouldBe(Utc(10, 10, 2));

    [Fact]
    public void Punch_window_starts_at_sync_from_local_midnight_without_a_watermark()
        => WeComSyncWindow.PunchFrom(null, SyncFrom, null, Shanghai).ShouldBe(SyncFromUtc);

    [Fact]
    public void Manual_from_overrides_the_watermark_at_local_midnight()
        => WeComSyncWindow.PunchFrom(Utc(10, 11, 2), SyncFrom, new DateOnly(2026, 10, 5), Shanghai).ShouldBe(Utc(10, 4, 16));

    [Theory]
    // 手动指定的日期早于 SyncFrom
    [InlineData(true)]
    // 水位往前 1 天落到 SyncFrom 之前
    [InlineData(false)]
    public void Punch_window_never_starts_before_sync_from(bool manual)
    {
        var from = manual
            ? WeComSyncWindow.PunchFrom(null, SyncFrom, new DateOnly(2026, 9, 20), Shanghai)
            : WeComSyncWindow.PunchFrom(Utc(10, 1, 2), SyncFrom, null, Shanghai);

        from.ShouldBe(SyncFromUtc);
    }

    [Theory]
    // 有水位：现在往前 31 天
    [InlineData(true, null, 10, 20, 2)]
    // 首次同步：从 SyncFrom 往前一个窗口（31 天）起，接住开始同步前提交、日子在之后的单
    [InlineData(false, null, 8, 30, 16)]
    // 手动指定：从那一天往前一个窗口（31 天）起，接住范围开始前就提交的单（如月底请下月初的假）
    [InlineData(true, 5, 9, 3, 16)]
    public void Approval_list_window_start(bool hasWatermark, int? manualDay, int month, int day, int hour)
    {
        var now = Utc(11, 20, 2);
        var manual = manualDay is { } d ? new DateOnly(2026, 10, d) : (DateOnly?)null;

        WeComSyncWindow.ApprovalFrom(hasWatermark ? Utc(11, 20, 1) : null, SyncFrom, manual, now, Shanghai).ShouldBe(Utc(month, day, hour));
    }

    [Fact]
    public void Approval_list_window_reaches_back_to_the_approval_watermark_after_a_long_outage()
    {
        // 审批这一步上次成功在 5 周前：从那时往前 1 天列起，而不是只看最近 31 天
        var now = Utc(11, 20, 2);

        WeComSyncWindow.ApprovalFrom(Utc(10, 16, 2), SyncFrom, null, now, Shanghai).ShouldBe(Utc(10, 15, 2));
    }

    [Fact]
    public void Approval_list_window_never_starts_more_than_one_window_before_sync_from()
        => WeComSyncWindow.ApprovalFrom(null, SyncFrom, new DateOnly(2026, 7, 1), Utc(10, 11, 2), Shanghai).ShouldBe(Utc(8, 30, 16));

    private static DateOnly D(int month, int day) => new(2026, month, day);

    [Fact]
    public void Recalculation_segments_merge_changes_skip_closed_periods_and_respect_the_day_limit()
    {
        var changed = new[] { (D(1, 10), D(1, 20)), (D(1, 15), D(2, 5)), (D(3, 1), D(3, 1)) };
        // 1 月已封账
        var closed = new[] { new ClosedRange(D(1, 1), D(1, 31), "2026-01") };

        var segments = WeComSyncWindow.RecalculationSegments(changed, closed, 3);

        segments.ShouldBe(new[] { (D(2, 1), D(2, 3)), (D(2, 4), D(2, 5)), (D(3, 1), D(3, 1)) });
    }

    [Fact]
    public void Recalculation_segments_are_empty_when_all_changes_are_closed()
        => WeComSyncWindow.RecalculationSegments(new[] { (D(1, 10), D(1, 12)) }, new[] { new ClosedRange(D(1, 1), D(1, 31), "2026-01") }, 62)
            .ShouldBeEmpty();

    [Fact]
    public void Day_rule_segments_run_from_local_midnight_to_the_midnight_after_the_last_day()
    {
        // 上海 10-01 ～ 11-05 共 36 天：30 + 6，起止都是当地零点
        var segments = WeComSyncWindow.SplitByLocalDays(D(10, 1), D(11, 5), 30, Shanghai);

        segments.ShouldBe(new[] { (Utc(9, 30, 16), Utc(10, 30, 16)), (Utc(10, 30, 16), Utc(11, 5, 16)) });
    }

    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-00000000000b");

    [Fact]
    public void Recalculation_targets_do_not_cross_people_with_each_others_dates()
    {
        // A 的请假批次覆盖 3 月，B 的补卡批次只有 3-10：B 只算 3-10，A 被切开的几段也互不重叠
        var changes = new (IReadOnlyCollection<Guid>, DateOnly, DateOnly)[] { (new[] { A }, D(3, 1), D(3, 31)), (new[] { B }, D(3, 10), D(3, 10)) };

        var targets = WeComSyncWindow.RecalculationTargets(changes, null, Array.Empty<ClosedRange>(), 62);

        targets.Select(t => (t.From, t.To, string.Join(",", t.EmployeeIds!))).ShouldBe(new[]
        {
            (D(3, 1), D(3, 9), $"{A}"), (D(3, 10), D(3, 10), $"{A},{B}"), (D(3, 11), D(3, 31), $"{A}")
        });
    }

    [Fact]
    public void Everyone_range_supersedes_changes_inside_it_and_skips_closed_days()
    {
        // 全员算 2-27 ～ 3-2，2 月已封账：A 的 2-20 ～ 3-1 不是封账就是已在全员区间里，不再单算；B 的 3-5 在区间外照算
        var changes = new (IReadOnlyCollection<Guid>, DateOnly, DateOnly)[] { (new[] { A }, D(2, 20), D(3, 1)), (new[] { B }, D(3, 5), D(3, 5)) };
        var closed = new[] { new ClosedRange(D(2, 1), D(2, 28), "2026-02") };

        var targets = WeComSyncWindow.RecalculationTargets(changes, (D(2, 27), D(3, 2)), closed, 62);

        targets.Select(t => (t.From, t.To, t.EmployeeIds is null ? "全员" : string.Join(",", t.EmployeeIds))).ShouldBe(new[]
        {
            (D(3, 1), D(3, 2), "全员"), (D(3, 5), D(3, 5), $"{B}")
        });
    }

    [Fact]
    public void Chunk_splits_101_accounts_into_100_and_1()
    {
        var accounts = Enumerable.Range(1, 101).Select(i => $"u{i:000}").ToList();

        var chunks = WeComSyncWindow.Chunk(accounts).ToList();

        chunks.Select(c => c.Count).ShouldBe(new[] { 100, 1 });
        chunks.SelectMany(c => c).ShouldBe(accounts);
    }
}

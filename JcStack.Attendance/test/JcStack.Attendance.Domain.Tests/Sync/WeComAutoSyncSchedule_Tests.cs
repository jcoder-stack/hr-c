using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComAutoSyncSchedule_Tests
{
    [Theory]
    // 周期还没结束、刚结束头两天（夜班次日下班卡、次日才出的日报）都整周期同步
    [InlineData("2026-10-20", false)]
    [InlineData("2026-11-01", false)]
    [InlineData("2026-11-02", false)]
    [InlineData("2026-11-03", true)]
    [InlineData("2026-11-27", true)]
    public void A_period_ended_more_than_two_days_ago_syncs_approvals_only(string today, bool approvalsOnly)
        => WeComAutoSyncSchedule.SyncsApprovalsOnly(new DateOnly(2026, 10, 31), DateOnly.Parse(today)).ShouldBe(approvalsOnly);

    [Theory]
    // 还没到第一个时间点
    [InlineData("08:30,23:00", "2026-11-15 08:29", null)]
    // 到点即算，过了第一个、没到第二个，仍是第一个
    [InlineData("08:30,23:00", "2026-11-15 08:30", "2026-11-15 08:30")]
    [InlineData("08:30,23:00", "2026-11-15 22:59", "2026-11-15 08:30")]
    [InlineData("08:30,23:00", "2026-11-15 23:40", "2026-11-15 23:00")]
    // 过了午夜不补昨天的 23:00
    [InlineData("08:30,23:00", "2026-11-16 00:10", null)]
    // 午夜前几分钟的时间点落在两次轮询之间，过了零点的那次轮询要接住它
    [InlineData("23:58", "2026-11-16 00:01", "2026-11-15 23:58")]
    [InlineData("23:58", "2026-11-16 00:20", null)]
    // 没有时间点就永远不到点
    [InlineData("", "2026-11-15 12:00", null)]
    public void The_due_slot_is_the_latest_time_already_reached(string times, string now, string? expected)
    {
        var due = WeComAutoSyncSchedule.DueSlot(WeComAutoSyncSchedule.Parse(times), DateTime.Parse(now));

        due.ShouldBe(expected == null ? null : DateTime.Parse(expected));
    }

    [Fact]
    public void A_mistyped_time_does_not_switch_off_the_others()
    {
        WeComAutoSyncSchedule.Parse("23:00, 8点半 ,08:30,25:00,08:30").Select(WeComAutoSyncSchedule.Text).ShouldBe(new[] { "08:30", "23:00" });
    }

    private static readonly DateTime Noon = new(2026, 11, 15, 4, 0, 0, DateTimeKind.Utc);

    private static (SyncRunStatus, DateTime?) Failed(int minutesAgo) => (SyncRunStatus.Failed, Noon.AddMinutes(-minutesAgo));

    [Fact]
    public void A_time_not_yet_tried_is_queued() => WeComAutoSyncSchedule.ShouldQueue([], Noon).ShouldBeTrue();

    [Theory]
    [InlineData(SyncRunStatus.Queued)]
    [InlineData(SyncRunStatus.Running)]
    [InlineData(SyncRunStatus.Succeeded)]
    [InlineData(SyncRunStatus.PartiallySucceeded)]
    public void A_time_that_is_still_going_or_already_went_through_is_not_queued_again(SyncRunStatus status)
        => WeComAutoSyncSchedule.ShouldQueue([Failed(60), (status, status is SyncRunStatus.Queued or SyncRunStatus.Running ? null : Noon.AddMinutes(-30))], Noon).ShouldBeFalse();

    [Theory]
    // 第一次失败后，下一次轮询就补
    [InlineData(new[] { 0 }, true)]
    // 第二次失败后要等满一个轮询间隔
    [InlineData(new[] { 30, 4 }, false)]
    [InlineData(new[] { 30, 5 }, true)]
    // 排满三次就不再补，等下一个时间点
    [InlineData(new[] { 90, 60, 30 }, false)]
    public void Failed_attempts_are_retried_up_to_the_cap_with_a_wait_before_the_last_one(int[] failedMinutesAgo, bool expected)
        => WeComAutoSyncSchedule.ShouldQueue(failedMinutesAgo.Select(Failed).ToList(), Noon).ShouldBe(expected);
}

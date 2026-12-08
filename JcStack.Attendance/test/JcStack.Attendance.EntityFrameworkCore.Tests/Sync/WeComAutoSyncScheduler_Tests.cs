using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Settings;
using NSubstitute;
using Shouldly;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.SettingManagement;
using Xunit;

namespace JcStack.Attendance.Sync;

/// <summary>时钟停在上海 08:00，只有 2026-01 这个周期在同步范围内（开始同步日期 2026-01-01）。</summary>
public class WeComAutoSyncScheduler_Tests : WeComPeriodSyncAppServiceTestBase
{
    private WeComAutoSyncScheduler Scheduler => GetRequiredService<WeComAutoSyncScheduler>();

    private Task SetTimesAsync(string times) => GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComAutoSyncTimes, times);

    [Fact]
    public async Task A_reached_time_queues_one_scheduled_sync_per_open_period_and_only_once()
    {
        // 当月没有花名册也照排
        await ConfigureAsync(roster: false);
        await SetTimesAsync("07:30,20:00");

        var first = await Scheduler.QueueDueAsync();
        var again = await Scheduler.QueueDueAsync();

        first.ShouldBe(new[] { Code });
        again.ShouldBeEmpty();
        var run = (await RunsAsync()).ShouldHaveSingleItem();
        (run.Trigger, run.Status, run.PeriodCode, run.StartedBy).ShouldBe((SyncTrigger.Scheduled, SyncRunStatus.Queued, Code, (Guid?)null));
        await Jobs.Received(1).EnqueueAsync(Arg.Is<WeComPeriodSyncArgs>(a => a.RunId == run.Id && a.PeriodCode == Code),
            Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task A_failed_scheduled_sync_is_retried_for_the_same_time_until_the_cap()
    {
        await ConfigureAsync();
        await SetTimesAsync("07:30");
        var queued = 0;
        for (var attempt = 0; attempt < WeComAutoSyncSchedule.MaxAttemptsPerSlot + 1; attempt++)
        {
            queued += (await Scheduler.QueueDueAsync()).Count;
            // 时钟不走：把失败时间写在很久以前，补跑的等待就已经过了
            await WithUnitOfWorkAsync(async () =>
            {
                var runs = GetRequiredService<ISyncRunRepository>();
                foreach (var run in (await runs.GetListAsync()).Where(r => r.Status == SyncRunStatus.Queued))
                {
                    run.Fail(Now.AddHours(-1), "企微接口调用失败");
                    await runs.UpdateAsync(run);
                }
            });
        }

        queued.ShouldBe(WeComAutoSyncSchedule.MaxAttemptsPerSlot);
    }

    [Fact]
    public async Task A_run_left_running_by_a_dead_process_is_closed_and_retried()
    {
        await ConfigureAsync();
        await SetTimesAsync("07:30");
        var interrupted = SyncRun.CreateQueued(Guid.NewGuid(), null, Code, null, Now.AddHours(-1), SyncTrigger.Scheduled);
        interrupted.Start(Now.AddHours(-1));
        await InsertRunAsync(interrupted);

        (await Scheduler.QueueDueAsync()).ShouldBe(new[] { Code });
        (await RunsAsync()).Select(r => r.Status).OrderBy(s => s).ShouldBe(new[] { SyncRunStatus.Failed, SyncRunStatus.Queued });
    }

    [Theory]
    // 没填时间点：不自动同步
    [InlineData("", false)]
    // 今天的时间点还没到
    [InlineData("09:00", false)]
    // 到点了但周期已封账
    [InlineData("07:30", true)]
    public async Task Nothing_is_queued_without_a_reached_time_or_an_open_period(string times, bool closed)
    {
        await ConfigureAsync();
        await SetTimesAsync(times);
        if (closed) await ClosePeriodAsync();

        (await Scheduler.QueueDueAsync()).ShouldBeEmpty();
        (await RunsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_manual_sync_today_does_not_stand_in_for_the_scheduled_one()
    {
        await ConfigureAsync();
        await SetTimesAsync("07:30");
        await InsertRunAsync(SyncRun.CreateQueued(Guid.NewGuid(), null, Code, null, Now));

        (await Scheduler.QueueDueAsync()).ShouldBe(new[] { Code });
    }
}

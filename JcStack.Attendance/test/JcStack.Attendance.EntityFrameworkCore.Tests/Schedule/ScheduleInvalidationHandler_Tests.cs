using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Timing;
using NSubstitute;
using Shouldly;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.EventBus.Local;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Schedule;

/// <summary>时钟冻结在 2026-01-15，地平线 3 个月。</summary>
public class ScheduleInvalidationHandler_Tests : AttendanceEntityFrameworkCoreTestBase
{
    [Fact]
    public async Task An_Event_Without_A_Year_Regenerates_From_Today_To_The_Horizon_And_A_Past_Year_Regenerates_Nothing()
    {
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            await WithUnitOfWorkAsync(() => GetRequiredService<ILocalEventBus>().PublishAsync(new ScheduleInvalidatedEto(null)));

            var args = capture.Captured.ShouldHaveSingleItem().ShouldBeOfType<RegenerateScheduleArgs>();
            args.EmployeeIds.ShouldBeNull();
            args.From.ShouldBe(new DateOnly(2026, 1, 15));
            args.To.ShouldBe(new DateOnly(2026, 4, 15));
        }

        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            await WithUnitOfWorkAsync(() => GetRequiredService<ILocalEventBus>().PublishAsync(new ScheduleInvalidatedEto(2025)));
            capture.Captured.ShouldBeEmpty();
        }
    }

    /// <summary>改的是过去的日子，排班行也得跟着改：按日期重排不设今天下界；地平线之外还没有排班，等地平线滚到那里自然按新日历生成。</summary>
    [Fact]
    public async Task Dated_Events_Enqueue_One_Regeneration_Per_Run_Of_Consecutive_Dates_Up_To_The_Regeneration_End()
    {
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        await WithUnitOfWorkAsync(() => GetRequiredService<ILocalEventBus>().PublishAsync(new ScheduleInvalidatedEto(2026,
            [new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 6), new DateOnly(2026, 4, 15), new DateOnly(2026, 4, 16), new DateOnly(2026, 6, 1)])));

        capture.Captured.Cast<RegenerateScheduleArgs>().Select(a => (a.EmployeeIds, a.From, a.To)).ShouldBe(
        [
            (null, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 6)),
            (null, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 1)),
            (null, new DateOnly(2026, 4, 15), new DateOnly(2026, 4, 15)),
        ]);
    }

    [Fact]
    public async Task The_Same_Invalidation_Twice_Enqueues_Only_One_Regeneration()
    {
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        var queue = Substitute.For<IScheduleRegenerationQueue>();
        queue.HasPendingEquivalentAsync(Arg.Any<RegenerateScheduleArgs>())
            .Returns(call => capture.Captured.Cast<RegenerateScheduleArgs>().Contains(call.Arg<RegenerateScheduleArgs>()));

        var handler = new ScheduleInvalidationHandler(
            GetRequiredService<IBackgroundJobManager>(), GetRequiredService<ICurrentTenant>(), GetRequiredService<IClock>(),
            GetRequiredService<ITenantTimeZoneProvider>(), GetRequiredService<ScheduleHorizonManager>(), queue);

        await WithUnitOfWorkAsync(async () =>
        {
            await handler.HandleEventAsync(new ScheduleInvalidatedEto(null));
            await handler.HandleEventAsync(new ScheduleInvalidatedEto(null));
        });

        capture.Captured.ShouldHaveSingleItem();
    }
}

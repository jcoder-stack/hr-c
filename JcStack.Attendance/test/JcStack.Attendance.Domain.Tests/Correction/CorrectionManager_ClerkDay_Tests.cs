using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Correction;

/// <summary>以文员为准落在系统休息日上：这条纠正一并排上班，解除时一并撤掉；HR 在排班页删掉这天的班，选择随之失效。</summary>
public class CorrectionManager_ClerkDay_Tests
{
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly DateOnly Saturday = new(2026, 9, 5);
    private static readonly Guid Shift = Guid.NewGuid();

    private readonly ICorrectionRepository _corrections = Substitute.For<ICorrectionRepository>();
    private readonly IScheduleOverrideRepository _overrides = Substitute.For<IScheduleOverrideRepository>();
    private readonly IBackgroundJobManager _jobs = Substitute.For<IBackgroundJobManager>();
    private readonly CorrectionManager _manager;

    public CorrectionManager_ClerkDay_Tests()
    {
        var closed = Substitute.For<IClosedPeriodGuard>();
        closed.GetClosedRangesAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>()).Returns(new List<ClosedRange>());
        _manager = new CorrectionManager(_corrections, Substitute.For<IPunchRecordRepository>(), Substitute.For<ILeaveRequestRepository>(), Substitute.For<IOutingRequestRepository>(),
            Substitute.For<IBusinessTripRequestRepository>(), closed, Substitute.For<IBlobContainer<CorrectionAttachmentContainer>>(), _jobs, _overrides);
        var clock = Substitute.For<IClock>();
        clock.Now.Returns(new DateTime(2026, 10, 23, 0, 0, 0, DateTimeKind.Utc));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(clock);
        services.AddSingleton(Substitute.For<ICurrentTenant>());
        _manager.LazyServiceProvider = new AbpLazyServiceProvider(services.BuildServiceProvider());
    }

    private static CorrectionDraft Draft(Guid? workdayShift)
        => new(Emp, Saturday, Saturday, new ClerkDayPayload(8m, ClerkMarks.None, "8", "仓储·9月", 0m, workdayShift), "一线人员对账：以文员表为准");

    [Fact]
    public async Task A_choice_that_needs_a_workday_schedules_one_linked_to_it_and_recalculates()
    {
        ScheduleOverride? inserted = null;
        await _overrides.InsertAsync(Arg.Do<ScheduleOverride>(o => inserted = o), Arg.Any<bool>(), Arg.Any<CancellationToken>());

        var correction = await _manager.CreateAsync(Draft(Shift), Array.Empty<CorrectionAttachmentSource>());

        inserted.ShouldNotBeNull();
        inserted.ShouldSatisfyAllConditions(
            o => o.Scope.ShouldBe(ScheduleOverrideScope.Employee), o => o.TargetId.ShouldBe(Emp), o => o.Date.ShouldBe(Saturday),
            o => o.Kind.ShouldBe(ScheduleOverrideKind.ScheduledWorkday), o => o.ShiftId.ShouldBe(Shift), o => o.CorrectionId.ShouldBe(correction.Id));
        await _jobs.Received(1).EnqueueAsync(Arg.Is<RecalculateAfterCorrectionArgs>(a => a.EmployeeId == Emp && a.From == Saturday && a.To == Saturday),
            Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task A_workday_choice_schedules_nothing()
    {
        await _manager.CreateAsync(Draft(null), Array.Empty<CorrectionAttachmentSource>());
        await _overrides.DidNotReceiveWithAnyArgs().InsertAsync(default!, default, default);
    }

    [Fact]
    public async Task A_day_hr_scheduled_by_hand_is_not_taken_over()
    {
        _overrides.FindAsync(ScheduleOverrideScope.Employee, Emp, Saturday, Arg.Any<CancellationToken>())
            .Returns(new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, Emp, Saturday, ScheduleOverrideKind.RestDay, null, "HR"));

        var ex = await Should.ThrowAsync<BusinessException>(() => _manager.CreateAsync(Draft(Shift), Array.Empty<CorrectionAttachmentSource>()));
        ex.Code.ShouldBe(AttendanceErrorCodes.FrontlineClerkDayUnavailable);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Revoking_the_choice_removes_only_the_schedule_it_added(bool linked, int deleted)
    {
        var correction = new AttendanceCorrection(Guid.NewGuid(), null, Emp, Saturday, Saturday, Draft(Shift).Payload, Draft(Shift).Reason);
        var schedule = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, Emp, Saturday, ScheduleOverrideKind.ScheduledWorkday, Shift, null);
        if (linked) schedule.LinkCorrection(correction.Id);
        _overrides.FindAsync(ScheduleOverrideScope.Employee, Emp, Saturday, Arg.Any<CancellationToken>()).Returns(schedule);

        await _manager.RevokeAsync(correction, null, "解除一线人员对账的选择");

        await _overrides.Received(deleted).DeleteAsync(schedule, Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await _jobs.Received(1).EnqueueAsync(Arg.Any<RecalculateAfterCorrectionArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Removing_the_added_schedule_revokes_the_choice()
    {
        var correction = new AttendanceCorrection(Guid.NewGuid(), null, Emp, Saturday, Saturday, Draft(Shift).Payload, Draft(Shift).Reason);
        _corrections.FindAsync(correction.Id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(correction);

        await _manager.RevokeForRemovedSchedulesAsync(new[] { correction.Id }, null);

        correction.Status.ShouldBe(CorrectionStatus.Revoked);
        await _jobs.Received(1).EnqueueAsync(Arg.Any<RecalculateAfterCorrectionArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }
}

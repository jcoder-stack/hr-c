using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Uow;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Settlement;

public class AttendancePeriodRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IAttendancePeriodRepository _periods;
    private readonly PeriodManager _manager;
    private readonly IEmployeeDayScheduleRepository _schedules;

    public AttendancePeriodRepository_Tests()
    {
        _periods = GetRequiredService<IAttendancePeriodRepository>(); _manager = GetRequiredService<PeriodManager>(); _schedules = GetRequiredService<IEmployeeDayScheduleRepository>();
    }

    private Task SeedScheduleAsync(DateOnly date) => WithUnitOfWorkAsync(() => _schedules.InsertAsync(new EmployeeDaySchedule(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, date,
        new ScheduleDecision(DayKind.ScheduledWorkday, Guid.NewGuid(), null, AssignmentSource.Manual, ScheduleDecidedBy.Pattern,
            date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-8), date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(16)))));

    [Fact]
    public async Task Should_Fill_Missing_Periods_From_Earliest_Schedule_To_Next_Period()
    {
        await SeedScheduleAsync(new DateOnly(2025, 12, 10));
        var periods = await WithUnitOfWorkAsync(() => _manager.EnsurePeriodsAsync());
        periods.Select(p => p.Code).ShouldBe(new[] { "2025-12", "2026-01", "2026-02" });   // 时钟 2026-01-15，起始日默认 1
        periods.All(p => p.Status == PeriodStatus.Open).ShouldBeTrue();
        (await WithUnitOfWorkAsync(() => _manager.EnsurePeriodsAsync())).Count.ShouldBe(3);
        (await WithUnitOfWorkAsync(() => _periods.GetContainingAsync(new DateOnly(2026, 1, 20))))!.Code.ShouldBe("2026-01");
        (await WithUnitOfWorkAsync(() => _schedules.GetMinDateAsync())).ShouldBe(new DateOnly(2025, 12, 10));
    }

    // 等锁期间别的请求已提交同一周期：拿到锁后必须按最新状态判断，否则会再插一条相同 Code
    [Fact]
    public async Task Should_Not_Duplicate_A_Period_Created_By_A_Rival_While_Waiting_For_The_Lock()
    {
        await SeedScheduleAsync(new DateOnly(2026, 1, 10));
        await WithUnitOfWorkAsync(() => _periods.InsertAsync(new AttendancePeriod(Guid.NewGuid(), null, "2026-01", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31))));
        var rivalId = Guid.NewGuid();
        GetRequiredService<IPeriodCreationLock>().AcquireAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            using var uow = GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
            await _periods.InsertAsync(new AttendancePeriod(rivalId, null, "2026-02", new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)));
            await uow.CompleteAsync();
        });

        var periods = await WithUnitOfWorkAsync(() => _manager.EnsurePeriodsAsync());

        periods.Select(p => p.Code).ShouldBe(new[] { "2026-01", "2026-02" });
        periods.Single(p => p.Code == "2026-02").Id.ShouldBe(rivalId);
        (await WithUnitOfWorkAsync(() => _periods.GetListAsync(null, null))).Count.ShouldBe(2);
    }

    // /periods 是页面加载时并发调用的读接口，周期齐全时不得排队等写锁
    [Fact]
    public async Task Should_Not_Take_The_Lock_When_No_Period_Is_Missing()
    {
        await SeedScheduleAsync(new DateOnly(2026, 1, 10));
        await WithUnitOfWorkAsync(() => _manager.EnsurePeriodsAsync());
        var creationLock = GetRequiredService<IPeriodCreationLock>();
        creationLock.ClearReceivedCalls();

        await WithUnitOfWorkAsync(() => _manager.EnsurePeriodsAsync());

        await creationLock.DidNotReceive().AcquireAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Should_Close_Reopen_And_Report_Closed_Ranges()
    {
        var p = new AttendancePeriod(Guid.NewGuid(), null, "2025-12", new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31));
        var now = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc); var user = Guid.NewGuid();
        p.Close(user, now, 480);
        p.Status.ShouldBe(PeriodStatus.Closed); p.ClosedBy.ShouldBe(user); p.StandardWorkdayMinutesSnapshot.ShouldBe(480); p.IsClosed.ShouldBeTrue();
        Should.Throw<BusinessException>(() => p.Close(user, now, 480)).Code.ShouldBe(AttendanceErrorCodes.PeriodAlreadyClosed);
        Should.Throw<BusinessException>(() => p.Reopen(user, " ", now)).Code.ShouldBe(AttendanceErrorCodes.PeriodReasonRequired);
        await WithUnitOfWorkAsync(() => _periods.InsertAsync(p));

        var closed = await WithUnitOfWorkAsync(() => _periods.GetClosedRangesAsync(new DateOnly(2025, 12, 20), new DateOnly(2026, 1, 10)));
        closed.Single().Code.ShouldBe("2025-12");
        closed.Covers(new DateOnly(2025, 12, 31)).ShouldBeTrue(); closed.Covers(new DateOnly(2026, 1, 1)).ShouldBeFalse();
        closed.FirstIntersecting(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)).ShouldBeNull();
        var guard = GetRequiredService<IClosedPeriodGuard>();
        await WithUnitOfWorkAsync(() => guard.ThrowIfIntersectsAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)));
        var ex = await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => guard.ThrowIfIntersectsAsync(new DateOnly(2025, 12, 31), new DateOnly(2026, 1, 2))));
        ex.Code.ShouldBe(AttendanceErrorCodes.PeriodClosed); ex.Data["Code"].ShouldBe("2025-12");

        p.Reopen(user, "补导入 12 月请假", now.AddHours(1));
        p.Status.ShouldBe(PeriodStatus.Reopened); p.ReopenReason.ShouldBe("补导入 12 月请假"); p.IsClosed.ShouldBeFalse();
        Should.Throw<BusinessException>(() => p.Reopen(user, "again", now)).Code.ShouldBe(AttendanceErrorCodes.PeriodNotClosed);
        await WithUnitOfWorkAsync(() => _periods.UpdateAsync(p));
        (await WithUnitOfWorkAsync(() => _periods.GetClosedRangesAsync(new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31)))).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => _periods.FindByCodeAsync("2025-12")))!.Id.ShouldBe(p.Id);
        (await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => _manager.GetRequiredAsync("2024-01")))).Code.ShouldBe(AttendanceErrorCodes.PeriodNotFound);
    }
}

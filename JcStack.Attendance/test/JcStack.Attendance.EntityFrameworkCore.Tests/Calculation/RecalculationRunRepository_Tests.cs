using System;
using System.Threading.Tasks;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Calculation;

public class RecalculationRunRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IRecalculationRunRepository _repository;
    private readonly IShiftRepository _shifts;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly ScheduleManager _scheduleManager;
    private readonly RecalculateEmployeesJob _job;
    private readonly IAttendanceDayRepository _days;

    public RecalculationRunRepository_Tests()
    {
        _repository = GetRequiredService<IRecalculationRunRepository>();
        _shifts = GetRequiredService<IShiftRepository>();
        _groups = GetRequiredService<IAttendanceGroupRepository>();
        _assignments = GetRequiredService<IEmployeeAssignmentRepository>();
        _scheduleManager = GetRequiredService<ScheduleManager>();
        _job = GetRequiredService<RecalculateEmployeesJob>();
        _days = GetRequiredService<IAttendanceDayRepository>();
    }

    private async Task SeedScheduleAsync(Guid employeeId, DateOnly from, DateOnly to)
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "S-" + Guid.NewGuid().ToString("N")[..6], "S", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17.5)) }, 0, 0);
        Guid? s = shift.Id;
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G-" + Guid.NewGuid().ToString("N")[..6], "G", WorkPattern.Weekly(s!.Value, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) });
        await WithUnitOfWorkAsync(async () =>
        {
            await _shifts.InsertAsync(shift); await _groups.InsertAsync(group);
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, employeeId, group.Id, from, null, AssignmentSource.Manual, null));
        });
        await WithUnitOfWorkAsync(() => _scheduleManager.GenerateAsync(new[] { employeeId }, from, to));
    }

    [Fact]
    public async Task Should_Accumulate_Progress_Atomically_And_Complete_When_All_Days_Counted()
    {
        var run = new RecalculationRun(Guid.NewGuid(), null, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 6), new[] { AttendanceTestData.EmployeeAId }, 2);
        await WithUnitOfWorkAsync(() => _repository.InsertAsync(run));
        var now = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);

        (await WithUnitOfWorkAsync(() => _repository.TryMarkRunningAsync(run.Id, now))).ShouldBeTrue();
        (await WithUnitOfWorkAsync(() => _repository.TryMarkRunningAsync(run.Id, now))).ShouldBeFalse();
        (await WithUnitOfWorkAsync(() => _repository.GetActiveOverlappingAsync(new DateOnly(2026, 1, 6), new DateOnly(2026, 1, 20)))).Count.ShouldBe(1);
        (await WithUnitOfWorkAsync(() => _repository.GetActiveOverlappingAsync(new DateOnly(2026, 1, 7), new DateOnly(2026, 1, 20)))).Count.ShouldBe(0);

        await WithUnitOfWorkAsync(() => _repository.AddProgressAsync(run.Id, 1, 0, 0, Array.Empty<RecalculationFailedItem>()));
        (await WithUnitOfWorkAsync(() => _repository.TryCompleteAsync(run.Id, now))).ShouldBeFalse();

        var item = new RecalculationFailedItem(Guid.NewGuid(), null, run.Id, AttendanceTestData.EmployeeAId, new DateOnly(2026, 1, 6), AttendanceErrorCodes.ShiftNotFound, "shift missing");
        await WithUnitOfWorkAsync(() => _repository.AddProgressAsync(run.Id, 0, 1, 0, new[] { item }));
        (await WithUnitOfWorkAsync(() => _repository.TryCompleteAsync(run.Id, now))).ShouldBeTrue();

        var reloaded = await WithUnitOfWorkAsync(() => _repository.GetAsync(run.Id));
        reloaded.Status.ShouldBe(RecalculationRunStatus.CompletedWithErrors);
        reloaded.Succeeded.ShouldBe(1); reloaded.Failed.ShouldBe(1); reloaded.CompletedAtUtc.ShouldBe(now); reloaded.StartedAtUtc.ShouldBe(now);
        reloaded.FailedItems.Count.ShouldBe(1); reloaded.EmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId });
        (await WithUnitOfWorkAsync(() => _repository.GetActiveOverlappingAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)))).Count.ShouldBe(0);
    }

    [Fact]
    public async Task Should_Abandon_Only_Active_Runs_And_Ignore_Late_Completion()
    {
        var run = new RecalculationRun(Guid.NewGuid(), null, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 6), new[] { AttendanceTestData.EmployeeAId }, 2);
        await WithUnitOfWorkAsync(() => _repository.InsertAsync(run));
        var now = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        (await WithUnitOfWorkAsync(() => _repository.TryAbandonAsync(run.Id, "作业卡死", now))).ShouldBeTrue();
        (await WithUnitOfWorkAsync(() => _repository.TryAbandonAsync(run.Id, "再来一次", now))).ShouldBeFalse();
        await WithUnitOfWorkAsync(() => _repository.AddProgressAsync(run.Id, 2, 0, 0, Array.Empty<RecalculationFailedItem>()));
        (await WithUnitOfWorkAsync(() => _repository.TryCompleteAsync(run.Id, now))).ShouldBeFalse();
        var reloaded = await WithUnitOfWorkAsync(() => _repository.GetAsync(run.Id));
        reloaded.Status.ShouldBe(RecalculationRunStatus.Abandoned); reloaded.AbandonReason.ShouldBe("作业卡死"); reloaded.AbandonedAtUtc.ShouldBe(now);
        (await WithUnitOfWorkAsync(() => _repository.GetActiveOverlappingAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)))).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => _repository.GetLatestOverlappingAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)))).ShouldNotBeNull();
    }

    [Fact]
    public async Task Should_Mark_Employee_Started_Only_Once_For_The_Same_Run()
    {
        var run = new RecalculationRun(Guid.NewGuid(), null, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 5), new[] { AttendanceTestData.EmployeeAId }, 1);
        await WithUnitOfWorkAsync(() => _repository.InsertAsync(run));
        var now = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);

        (await WithUnitOfWorkAsync(() => _repository.TryMarkEmployeeStartedAsync(run.Id, AttendanceTestData.EmployeeAId, now))).ShouldBeTrue();
        (await WithUnitOfWorkAsync(() => _repository.TryMarkEmployeeStartedAsync(run.Id, AttendanceTestData.EmployeeAId, now))).ShouldBeFalse();
        // 换一个员工，同一个 Run 下互不影响
        (await WithUnitOfWorkAsync(() => _repository.TryMarkEmployeeStartedAsync(run.Id, AttendanceTestData.EmployeeBId, now))).ShouldBeTrue();
    }

    [Fact]
    public async Task Should_Not_Double_Count_Progress_When_Job_Retries_The_Same_Employee()
    {
        var from = new DateOnly(2026, 1, 5);
        var to = new DateOnly(2026, 1, 5);
        await SeedScheduleAsync(AttendanceTestData.EmployeeAId, from, to);

        var run = new RecalculationRun(Guid.NewGuid(), null, from, to, new[] { AttendanceTestData.EmployeeAId }, 1);
        await WithUnitOfWorkAsync(() => _repository.InsertAsync(run));

        var args = new RecalculateEmployeesArgs(null, run.Id, new[] { AttendanceTestData.EmployeeAId }, from, to);
        // 模拟作业框架把整个作业重跑一遍（例如巡检入队失败触发重试）：同一个员工被执行两次
        await _job.ExecuteAsync(args);
        await _job.ExecuteAsync(args);

        var reloaded = await WithUnitOfWorkAsync(() => _repository.GetAsync(run.Id));
        reloaded.Succeeded.ShouldBe(1);
        reloaded.Status.ShouldBe(RecalculationRunStatus.Completed);
    }

    [Fact]
    public async Task An_Abandoned_Run_Writes_No_Day_Results_When_Its_Queued_Batch_Runs()
    {
        var day = new DateOnly(2026, 1, 5);
        await SeedScheduleAsync(AttendanceTestData.EmployeeAId, day, day);
        var run = new RecalculationRun(Guid.NewGuid(), null, day, day, new[] { AttendanceTestData.EmployeeAId }, 1);
        await WithUnitOfWorkAsync(() => _repository.InsertAsync(run));
        (await WithUnitOfWorkAsync(() => _repository.TryAbandonAsync(run.Id, "作业卡死", new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc)))).ShouldBeTrue();

        await _job.ExecuteAsync(new RecalculateEmployeesArgs(null, run.Id, new[] { AttendanceTestData.EmployeeAId }, day, day));

        (await WithUnitOfWorkAsync(() => _days.FindAsync(AttendanceTestData.EmployeeAId, day))).ShouldBeNull();
        var reloaded = await WithUnitOfWorkAsync(() => _repository.GetAsync(run.Id));
        reloaded.Status.ShouldBe(RecalculationRunStatus.Abandoned);
        reloaded.Succeeded.ShouldBe(0);
    }
}

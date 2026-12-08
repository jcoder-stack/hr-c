using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Calculation;

public class RecalculationRunManager_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly RecalculationRunManager _manager;
    private readonly IRecalculationRunRepository _runs;
    private readonly IAttendanceDayRepository _days;
    private readonly IShiftRepository _shifts;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IPunchRecordRepository _punches;
    private static readonly DateOnly From = new(2026, 1, 5), To = new(2026, 1, 9);

    public RecalculationRunManager_Tests()
    {
        _manager = GetRequiredService<RecalculationRunManager>(); _runs = GetRequiredService<IRecalculationRunRepository>(); _days = GetRequiredService<IAttendanceDayRepository>();
        _shifts = GetRequiredService<IShiftRepository>(); _groups = GetRequiredService<IAttendanceGroupRepository>(); _assignments = GetRequiredService<IEmployeeAssignmentRepository>(); _punches = GetRequiredService<IPunchRecordRepository>();
    }

    private async Task<Guid> SeedAsync(Guid employeeId)
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "S-" + Guid.NewGuid().ToString("N")[..6], "S", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17.5)) }, 0, 0);
        Guid? s = shift.Id;
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G-" + Guid.NewGuid().ToString("N")[..6], "G", WorkPattern.Weekly(s!.Value, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) });
        await WithUnitOfWorkAsync(async () =>
        {
            await _shifts.InsertAsync(shift); await _groups.InsertAsync(group);
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, employeeId, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null));
            await _punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, employeeId, new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), PunchSource.WeCom, PunchKind.Normal, employeeId.ToString("N") + "|2026-01-05 08:00", null, null));
        });
        return shift.Id;
    }

    [Fact]
    public async Task Should_Run_Synchronously_In_Tests_And_Complete()
    {
        await SeedAsync(AttendanceTestData.EmployeeAId);
        var run = await WithUnitOfWorkAsync(() => _manager.StartAsync(From, To, new[] { AttendanceTestData.EmployeeAId }));
        run.TotalDays.ShouldBe(5);

        var reloaded = await WithUnitOfWorkAsync(() => _runs.GetAsync(run.Id));
        reloaded.Status.ShouldBe(RecalculationRunStatus.Completed);
        (reloaded.Succeeded + reloaded.Skipped).ShouldBe(5); reloaded.Succeeded.ShouldBe(5); reloaded.CompletedAtUtc.ShouldNotBeNull();
        var days = await WithUnitOfWorkAsync(() => _days.GetListAsync(AttendanceTestData.EmployeeAId, From, To));
        days.Count.ShouldBe(5); days.ShouldAllBe(d => d.RecalculationRunId == run.Id);
        days[0].Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.MissingCheckOut);
    }

    [Fact]
    public async Task Period_Run_Visits_Leavers_Who_Still_Have_Day_Results()
    {
        await SeedAsync(AttendanceTestData.EmployeeAId);
        var first = await WithUnitOfWorkAsync(() => _manager.StartAsync(From, To, new[] { AttendanceTestData.EmployeeAId }));
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(AttendanceTestData.EmployeeAId, From, To))).Count.ShouldBe(5);

        // 员工离职、离职日在区间之前：排班行随之消失，但旧的日结果还在；整期重算不能只看在职员工，否则这些行永远清不掉
        var employees = GetRequiredService<Directory.IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var e = await employees.GetAsync(AttendanceTestData.EmployeeAId);
            e.Terminate(From.AddDays(-1));
            await employees.UpdateAsync(e);
        });
        var run = await WithUnitOfWorkAsync(() => _manager.StartAsync(From, To, null));
        run.EmployeeIds.ShouldContain(AttendanceTestData.EmployeeAId);
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(AttendanceTestData.EmployeeAId, From, To))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Period_Run_Covers_An_Employee_Who_Left_After_The_Period_And_Was_Never_Calculated()
    {
        // 先导离职记录、后补算历史周期：人已是离职状态、区间内还没有日结果，但那段日子他在职，必须算出来
        await SeedAsync(AttendanceTestData.EmployeeAId);
        var employees = GetRequiredService<Directory.IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var e = await employees.GetAsync(AttendanceTestData.EmployeeAId);
            await employees.UpdateAsync(e.Terminate(To.AddMonths(1)));
        });

        var run = await WithUnitOfWorkAsync(() => _manager.StartAsync(From, To, null));

        run.EmployeeIds.ShouldContain(AttendanceTestData.EmployeeAId);
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(AttendanceTestData.EmployeeAId, From, To))).Count.ShouldBe(5);
    }

    [Fact]
    public async Task StartAsync_Rejects_When_The_Settlement_Lock_Is_Busy()
    {
        await SeedAsync(AttendanceTestData.EmployeeAId);
        GetRequiredService<ISettlementLock>().TryAcquireAsync(Arg.Any<CancellationToken>()).Returns(false);

        var ex = await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => _manager.StartAsync(From, To, new[] { AttendanceTestData.EmployeeAId })));

        ex.Code.ShouldBe(AttendanceErrorCodes.SettlementBusy);
        (await WithUnitOfWorkAsync(() => _runs.GetRunCountAsync())).ShouldBe(0);
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(AttendanceTestData.EmployeeAId, From, To))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Should_Reject_Invalid_Range_And_Overlapping_Active_Run_And_Complete_Empty_Target_Immediately()
    {
        (await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => _manager.StartAsync(From, From.AddDays(62), null)))).Code.ShouldBe(AttendanceErrorCodes.RecalculationRangeTooLarge);
        (await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => _manager.StartAsync(To, From, null)))).Code.ShouldBe(AttendanceErrorCodes.RecalculationRangeTooLarge);

        var empty = await WithUnitOfWorkAsync(() => _manager.StartAsync(From, To, Array.Empty<Guid>()));
        empty.Status.ShouldBe(RecalculationRunStatus.Completed); empty.TotalDays.ShouldBe(0);

        var queued = new RecalculationRun(Guid.NewGuid(), null, From, To, new[] { AttendanceTestData.EmployeeAId }, 5);
        await WithUnitOfWorkAsync(() => _runs.InsertAsync(queued));
        var ex = await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => _manager.StartAsync(From.AddDays(4), To.AddDays(10), new[] { AttendanceTestData.EmployeeAId })));
        ex.Code.ShouldBe(AttendanceErrorCodes.RecalculationAlreadyRunning); ex.Data["RunId"].ShouldBe(queued.Id);
    }

    [Fact]
    public async Task StartAsync_Enqueues_Targets_In_Batches_Of_The_Configured_Size()
    {
        var employeeIds = Enumerable.Range(0, 60).Select(_ => Guid.NewGuid()).ToList();

        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        await WithUnitOfWorkAsync(() => _manager.StartAsync(From, To, employeeIds));

        capture.Captured.Count.ShouldBe(3);
        capture.Captured.Cast<RecalculateEmployeesArgs>().Select(a => a.EmployeeIds.Count).ShouldBe(new[] { 25, 25, 10 });
    }
}

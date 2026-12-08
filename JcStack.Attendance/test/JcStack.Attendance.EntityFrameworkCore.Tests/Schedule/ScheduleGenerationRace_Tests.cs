using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using NSubstitute;
using Shouldly;
using Volo.Abp.Uow;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ScheduleGenerationRace_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly Guid Emp = AttendanceTestData.EmployeeAId;
    private static readonly DateOnly Monday = new(2026, 3, 2);

    private readonly ScheduleManager _manager;
    private readonly IEmployeeDayScheduleRepository _schedules;

    public ScheduleGenerationRace_Tests()
    {
        _manager = GetRequiredService<ScheduleManager>();
        _schedules = GetRequiredService<IEmployeeDayScheduleRepository>();
    }

    private async Task<Guid> SeedGroupAsync()
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "S-" + Guid.NewGuid().ToString("N")[..6], "S",
            new[] { new CheckInSegment(0, TimeSpan.FromHours(9), TimeSpan.FromHours(18)) }, 0, 0);
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G-" + Guid.NewGuid().ToString("N")[..6], "G",
            WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Sunday }), Array.Empty<OvertimeRule>());
        await WithUnitOfWorkAsync(async () =>
        {
            await GetRequiredService<IShiftRepository>().InsertAsync(shift);
            await GetRequiredService<IAttendanceGroupRepository>().InsertAsync(group);
            await GetRequiredService<IEmployeeAssignmentRepository>().InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, Monday, null, AssignmentSource.Manual, null));
        });
        return shift.Id;
    }

    // 等锁期间对手已提交同一员工同一天的排班：拿到锁后必须按最新状态判断，否则会再插一行
    [Fact]
    public async Task Should_Not_Duplicate_A_Row_Committed_By_A_Rival_While_Waiting_For_The_Lock()
    {
        var shiftId = await SeedGroupAsync();
        var rivalRow = Guid.NewGuid();
        var decision = (await WithUnitOfWorkAsync(() => _manager.ResolveAsync(Emp, Monday)))!;
        decision.ShiftId.ShouldBe(shiftId);
        GetRequiredService<IScheduleGenerationLock>().AcquireAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            using var uow = GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
            await _schedules.InsertAsync(new EmployeeDaySchedule(rivalRow, null, Emp, Monday, decision));
            await uow.CompleteAsync();
        });

        var result = await WithUnitOfWorkAsync(() => _manager.GenerateAsync(new[] { Emp }, Monday, Monday));

        result.DaysChanged.ShouldBe(0);
        var rows = await WithUnitOfWorkAsync(() => _schedules.GetListByEmployeesAsync(new[] { Emp }, Monday, Monday));
        rows.Select(r => r.Id).ShouldBe(new[] { rivalRow });
    }

    // 候选人是生成时才解析出来的：全员重排同样要锁住这批人，否则并发的全员重排仍会重复写入
    [Fact]
    public async Task Should_Lock_The_Resolved_Employees_When_Regenerating_Everyone()
    {
        await SeedGroupAsync();
        var generationLock = GetRequiredService<IScheduleGenerationLock>();

        await WithUnitOfWorkAsync(() => _manager.GenerateAsync(null, Monday, Monday));

        await generationLock.Received(1).AcquireAsync(Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(Emp)), Arg.Any<CancellationToken>());
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settings;
using NSubstitute;
using Shouldly;
using Volo.Abp.Settings;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ScheduleRegenerationEnd_Tests
{
    private static readonly DateOnly Today = new(2026, 9, 10);
    private static readonly DateOnly HorizonEnd = new(2026, 12, 10); // Today + 3 个月
    private static readonly Guid ActiveGroupId = Guid.NewGuid();

    [Fact]
    public async Task Upper_Bound_Is_Raised_Even_When_Only_Part_Of_The_Employees_Overshoot_The_Horizon()
    {
        // 旧写法按人 MAX 后取 MIN：没超出地平线的员工会把上界压回 HorizonEnd，那部分尾巴就动不了
        var overshooting = Guid.NewGuid();
        var withinHorizon = Guid.NewGuid();
        var beyondHorizon = HorizonEnd.AddDays(15);
        var manager = BuildManager(
            assignedAtHorizon: new[] { overshooting, withinHorizon },
            employees: new[] { NewEmployee(overshooting), NewEmployee(withinHorizon) },
            perEmployeeMaxScheduled: new Dictionary<Guid, DateOnly> { [overshooting] = beyondHorizon, [withinHorizon] = HorizonEnd.AddDays(-30) });

        var end = await manager.GetRegenerationEndAsync(Today);

        end.ShouldBe(beyondHorizon);
    }

    [Fact]
    public async Task An_Employee_Without_Any_Schedule_Row_Does_Not_Pull_The_Upper_Bound_Back_To_The_Horizon()
    {
        // 旧写法只要有一个期望员工一行排班都没有就整体返回 null（如刚入职还没重排过），上界因此退回地平线
        var overshooting = Guid.NewGuid();
        var justHired = Guid.NewGuid();
        var beyondHorizon = HorizonEnd.AddDays(30);
        var manager = BuildManager(
            assignedAtHorizon: new[] { overshooting, justHired },
            employees: new[] { NewEmployee(overshooting), NewEmployee(justHired) },
            perEmployeeMaxScheduled: new Dictionary<Guid, DateOnly> { [overshooting] = beyondHorizon });

        var end = await manager.GetRegenerationEndAsync(Today);

        end.ShouldBe(beyondHorizon);
    }

    [Fact]
    public async Task Upper_Bound_Is_Capped_At_The_Max_Schedule_Range_Days()
    {
        var employeeId = Guid.NewGuid();
        var farBeyondCap = Today.AddDays(AttendanceConsts.MaxScheduleRangeDays + 60);
        var manager = BuildManager(
            assignedAtHorizon: new[] { employeeId },
            employees: new[] { NewEmployee(employeeId) },
            perEmployeeMaxScheduled: new Dictionary<Guid, DateOnly> { [employeeId] = farBeyondCap });

        var end = await manager.GetRegenerationEndAsync(Today);

        end.ShouldBe(Today.AddDays(AttendanceConsts.MaxScheduleRangeDays));
    }

    private static Employee NewEmployee(Guid id) => new(id, null, "E-" + id.ToString("N")[..6]);

    private static ScheduleHorizonManager BuildManager(IReadOnlyCollection<Guid> assignedAtHorizon, IReadOnlyCollection<Employee> employees,
        IReadOnlyDictionary<Guid, DateOnly> perEmployeeMaxScheduled, int horizonMonths = 3)
    {
        var groupOf = assignedAtHorizon.ToDictionary(id => id, _ => ActiveGroupId);

        var assignments = Substitute.For<IEmployeeAssignmentRepository>();
        assignments.GetEmployeeIdsActiveInRangeAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<IReadOnlyCollection<Guid>?>(), Arg.Any<CancellationToken>())
            .Returns(assignedAtHorizon.ToList());
        assignments.GetListByEmployeesInRangeAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<IReadOnlyCollection<Guid>>().Where(groupOf.ContainsKey)
                .Select(id => new EmployeeAssignment(Guid.NewGuid(), null, id, groupOf[id], new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null)).ToList());

        var groups = Substitute.For<IAttendanceGroupRepository>();
        groups.GetListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<AttendanceGroup> { NewActiveGroup() });

        var employeeRepository = Substitute.For<IEmployeeRepository>();
        employeeRepository.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ci => employees.Where(e => ci.Arg<IReadOnlyCollection<Guid>>().Contains(e.Id)).ToList());

        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        schedules.GetMaxScheduledDateAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var ids = ci.Arg<IEnumerable<Guid>>();
                var dates = ids.Where(perEmployeeMaxScheduled.ContainsKey).Select(id => perEmployeeMaxScheduled[id]).ToList();
                return dates.Count == 0 ? (DateOnly?)null : dates.Max();
            });

        var settingProvider = Substitute.For<ISettingProvider>();
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonMonths).Returns(horizonMonths.ToString());

        return new ScheduleHorizonManager(assignments, groups, schedules, employeeRepository, settingProvider);
    }

    private static AttendanceGroup NewActiveGroup()
        => new(ActiveGroupId, null, "AG", "活跃组", WorkPattern.Weekly(Guid.NewGuid(), new[] { DayOfWeek.Sunday }), new[]
        {
            new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, null)
        });
}

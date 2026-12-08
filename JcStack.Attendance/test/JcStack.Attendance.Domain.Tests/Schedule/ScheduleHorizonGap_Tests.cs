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

public class ScheduleHorizonGap_Tests
{
    private static readonly DateOnly Today = new(2026, 9, 9);
    private static readonly Guid ActiveGroupId = Guid.NewGuid();
    private static readonly Guid DeletedGroupId = Guid.NewGuid();

    [Fact]
    public async Task FindHorizonGapsAsync_Ignores_Employees_Who_No_Longer_Resolve_To_A_Group()
    {
        // 已无分配管辖的员工留下的历史排班不该把缺口判定钉住
        var covered = Guid.NewGuid();
        var onDeletedGroup = Guid.NewGuid();
        var (manager, _) = BuildManager(
            assignedAtHorizon: new[] { covered, onDeletedGroup },
            employees: new[] { NewEmployee(covered), NewEmployee(onDeletedGroup) },
            coverageByEmployee: new Dictionary<Guid, EmployeeScheduleCoverage>
            {
                [covered] = Contiguous(covered, Today, Today.AddMonths(3)),
                // 若过滤失效、此人被误判为目标，这段残缺覆盖会让缺口非空，断言随之失败
                [onDeletedGroup] = Contiguous(onDeletedGroup, Today, Today),
            },
            groupByEmployee: new Dictionary<Guid, Guid> { [covered] = ActiveGroupId, [onDeletedGroup] = DeletedGroupId });

        var check = await manager.FindHorizonGapsAsync(Today, 3);

        check.Gaps.ShouldBeEmpty();
    }

    [Fact]
    public async Task FindHorizonGapsAsync_Ignores_Employees_Who_Have_Left()
    {
        // 离职员工留下的历史排班不该把缺口判定钉住
        var covered = Guid.NewGuid();
        var left = Guid.NewGuid();
        var (manager, _) = BuildManager(
            assignedAtHorizon: new[] { covered, left },
            employees: new[] { NewEmployee(covered), NewEmployee(left).Terminate(Today.AddDays(-1)) },
            coverageByEmployee: new Dictionary<Guid, EmployeeScheduleCoverage>
            {
                [covered] = Contiguous(covered, Today, Today.AddMonths(3)),
                // 若过滤失效、此人被误判为目标，这段残缺覆盖会让缺口非空，断言随之失败
                [left] = Contiguous(left, Today, Today),
            });

        var check = await manager.FindHorizonGapsAsync(Today, 3);

        check.Gaps.ShouldBeEmpty();
    }

    [Fact]
    public async Task FindHorizonGapsAsync_Reports_Zero_Expected_When_No_One_Resolves()
    {
        // 目录批量失活、考勤组被误删等场景下，地平线当天可能一个应有排班的员工都解析不出来——
        // 与「有人被排除、但还有别人」不同，这种「一个都不剩」的情形不该再去查覆盖区间，也不能被误判成「整段已覆盖」
        var onDeletedGroup = Guid.NewGuid();
        var (manager, schedules) = BuildManager(
            assignedAtHorizon: new[] { onDeletedGroup },
            employees: new[] { NewEmployee(onDeletedGroup) },
            coverageByEmployee: new Dictionary<Guid, EmployeeScheduleCoverage>(),
            groupByEmployee: new Dictionary<Guid, Guid> { [onDeletedGroup] = DeletedGroupId });

        var check = await manager.FindHorizonGapsAsync(Today, 3);

        check.ExpectedEmployeeCount.ShouldBe(0);
        check.Gaps.ShouldBeEmpty();
        await schedules.DidNotReceive().GetCoverageAsync(
            Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FindHorizonGapsAsync_Reports_The_Gap_Of_The_Employee_Who_Is_Behind()
    {
        var ahead = Guid.NewGuid();
        var lagging = Guid.NewGuid();
        var laggingLast = Today.AddMonths(3).AddDays(-4);
        var (manager, _) = BuildManager(
            assignedAtHorizon: new[] { ahead, lagging },
            employees: new[] { NewEmployee(ahead), NewEmployee(lagging) },
            coverageByEmployee: new Dictionary<Guid, EmployeeScheduleCoverage>
            {
                [ahead] = Contiguous(ahead, Today, Today.AddMonths(3)),
                [lagging] = Contiguous(lagging, Today, laggingLast),
            });

        var check = await manager.FindHorizonGapsAsync(Today, 3);

        var gap = check.Gaps.ShouldHaveSingleItem();
        gap.From.ShouldBe(laggingLast.AddDays(1));
        gap.To.ShouldBe(Today.AddMonths(3));
        gap.EmployeeIds.ShouldBe(new[] { lagging });
    }

    [Fact]
    public async Task FindHorizonGapsAsync_Queries_Coverage_Over_The_Whole_Horizon_Not_Just_Its_End()
    {
        // 中间的洞只有把整段区间交给仓储才看得见；只查地平线当天会退回旧的标量判定
        var covered = Guid.NewGuid();
        var (manager, schedules) = BuildManager(
            assignedAtHorizon: new[] { covered },
            employees: new[] { NewEmployee(covered) },
            coverageByEmployee: new Dictionary<Guid, EmployeeScheduleCoverage>
            {
                [covered] = Contiguous(covered, Today, Today.AddMonths(3)),
            });

        await manager.FindHorizonGapsAsync(Today, 3);

        await schedules.Received(1).GetCoverageAsync(
            Arg.Any<IReadOnlyCollection<Guid>>(),
            Today,
            Today.AddMonths(3),
            Arg.Any<CancellationToken>());
    }

    /// <summary>区间是今天起 3 个月（到第 91 天）；偏移都按天数。</summary>
    [Theory]
    [InlineData(30, null, null, false, 30, 91)]     // 分配下月才生效：本月本就不该有排班行，起点跟着分配走
    [InlineData(-365, null, null, false, 0, 91)]    // 分配去年就生效：起点仍是区间起点
    [InlineData(0, 30, null, false, 0, 30)]         // 分配月中到期、之后没有新分配：终点跟着失效日走
    [InlineData(0, null, 30, false, 0, 30)]         // 离职日落在区间里
    [InlineData(30, null, null, true, 0, 91)]       // 配了默认组：分配生效前的日子会回落默认组照常出行，起点不推迟
    [InlineData(0, 30, null, true, 0, 91)]          // 配了默认组：分配失效后仍回落默认组，终点不提前
    [InlineData(0, null, 30, true, 0, 30)]          // 默认组回落免不掉离职：人已离职，终点仍收窄到离职日
    public async Task Windows_Follow_The_Assignment_And_The_Leave_Date_Unless_A_Default_Group_Can_Fall_Back(
        int effective, int? expiry, int? leave, bool defaultGroup, int from, int to)
    {
        var windows = await BuildWindowsAsync(Today.AddDays(effective), expiry is { } e ? Today.AddDays(e) : null, leave is { } l ? Today.AddDays(l) : null, defaultGroup);

        var window = windows.ShouldHaveSingleItem();
        (window.From, window.To).ShouldBe((Today.AddDays(from), Today.AddDays(to)));
    }

    [Fact]
    public async Task Windows_Exclude_Employees_Falling_Back_To_A_Deleted_Default_Group()
    {
        // 默认组那一行已经被删、设置却没同步清掉时，靠默认组兜底的员工不该被当成整段有效
        var employeeId = Guid.NewGuid();
        var deletedDefaultGroupId = Guid.NewGuid();
        var employee = NewEmployee(employeeId);

        var assignments = Substitute.For<IEmployeeAssignmentRepository>();
        assignments.GetEmployeeIdsActiveInRangeAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<IReadOnlyCollection<Guid>?>(), Arg.Any<CancellationToken>())
            .Returns(new List<Guid>());
        assignments.GetListByEmployeesInRangeAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(new List<EmployeeAssignment>());

        // 被删掉的默认组不在列表里
        var groups = Substitute.For<IAttendanceGroupRepository>();
        groups.GetListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<AttendanceGroup> { NewActiveGroup() });

        var employeeRepository = Substitute.For<IEmployeeRepository>();
        employeeRepository.GetActiveListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<Employee> { employee });
        employeeRepository.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new List<Employee> { employee });

        var settingProvider = Substitute.For<ISettingProvider>();
        settingProvider.GetOrNullAsync(AttendanceSettings.DefaultAttendanceGroupId).Returns(deletedDefaultGroupId.ToString());

        var manager = new ScheduleHorizonManager(assignments, groups, Substitute.For<IEmployeeDayScheduleRepository>(), employeeRepository, settingProvider);

        var windows = await manager.GetHorizonWindowsAsync(Today, Today.AddMonths(3), CancellationToken.None);

        windows.ShouldBeEmpty();
    }

    [Fact]
    public async Task Windows_Still_Count_An_Employee_Assigned_Only_To_A_Deactivated_Group()
    {
        // 生成器不看组是否停用，地平线也不能看：这边把人剔掉、那边照常写行，缺口判定与生成会互相打架
        var employeeId = Guid.NewGuid();
        var deactivatedGroupId = Guid.NewGuid();
        var employee = NewEmployee(employeeId);

        var assignments = Substitute.For<IEmployeeAssignmentRepository>();
        assignments.GetEmployeeIdsActiveInRangeAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<IReadOnlyCollection<Guid>?>(), Arg.Any<CancellationToken>())
            .Returns(new List<Guid> { employeeId });
        assignments.GetListByEmployeesInRangeAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(new List<EmployeeAssignment>
            {
                new(Guid.NewGuid(), null, employeeId, deactivatedGroupId, Today.AddYears(-1), null, AssignmentSource.Manual, null)
            });

        var groups = Substitute.For<IAttendanceGroupRepository>();
        groups.GetListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new List<AttendanceGroup> { NewActiveGroup(deactivatedGroupId).SetActive(false) });

        var employeeRepository = Substitute.For<IEmployeeRepository>();
        employeeRepository.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new List<Employee> { employee });

        var manager = new ScheduleHorizonManager(assignments, groups, Substitute.For<IEmployeeDayScheduleRepository>(), employeeRepository,
            Substitute.For<ISettingProvider>());

        var windows = await manager.GetHorizonWindowsAsync(Today, Today.AddMonths(3), CancellationToken.None);

        windows.ShouldHaveSingleItem().EmployeeId.ShouldBe(employeeId);
    }

    private static readonly Guid DefaultGroupId = Guid.NewGuid();

    private static async Task<List<EmployeeScheduleWindow>> BuildWindowsAsync(
        DateOnly assignmentEffective, DateOnly? assignmentExpiry = null, DateOnly? leaveDate = null, bool defaultGroupConfigured = false)
    {
        var employeeId = Guid.NewGuid();
        var employee = NewEmployee(employeeId);
        if (leaveDate is { } leave) employee.Terminate(leave);

        var assignments = Substitute.For<IEmployeeAssignmentRepository>();
        assignments.GetEmployeeIdsActiveInRangeAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<IReadOnlyCollection<Guid>?>(), Arg.Any<CancellationToken>())
            .Returns(new List<Guid> { employeeId });
        assignments.GetListByEmployeesInRangeAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(new List<EmployeeAssignment>
            {
                new(Guid.NewGuid(), null, employeeId, ActiveGroupId, assignmentEffective, assignmentExpiry, AssignmentSource.Manual, null)
            });

        var knownGroups = new List<AttendanceGroup> { NewActiveGroup() };

        var employeeRepository = Substitute.For<IEmployeeRepository>();
        employeeRepository.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new List<Employee> { employee });

        var settingProvider = Substitute.For<ISettingProvider>();
        if (defaultGroupConfigured)
        {
            // 默认组本身是一个独立的组，和分配指向的那个组区分开，才能真正落到「有可回落默认组」的分支
            knownGroups.Add(NewActiveGroup(DefaultGroupId));
            settingProvider.GetOrNullAsync(AttendanceSettings.DefaultAttendanceGroupId).Returns(DefaultGroupId.ToString());
            employeeRepository.GetActiveListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<Employee> { employee });
        }

        var groups = Substitute.For<IAttendanceGroupRepository>();
        groups.GetListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(knownGroups);

        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();

        var manager = new ScheduleHorizonManager(assignments, groups, schedules, employeeRepository, settingProvider);

        return await manager.GetHorizonWindowsAsync(Today, Today.AddMonths(3), CancellationToken.None);
    }

    private static EmployeeScheduleCoverage Contiguous(Guid id, DateOnly first, DateOnly last)
        => new(id, first, last, last.DayNumber - first.DayNumber + 1);

    private static Employee NewEmployee(Guid id) => new(id, null, "E-" + id.ToString("N")[..6]);

    private static (ScheduleHorizonManager Manager, IEmployeeDayScheduleRepository Schedules) BuildManager(
        IReadOnlyCollection<Guid> assignedAtHorizon, IReadOnlyCollection<Employee> employees,
        IReadOnlyDictionary<Guid, EmployeeScheduleCoverage> coverageByEmployee, IReadOnlyDictionary<Guid, Guid>? groupByEmployee = null)
    {
        var groupOf = groupByEmployee ?? assignedAtHorizon.ToDictionary(id => id, _ => ActiveGroupId);

        var assignments = Substitute.For<IEmployeeAssignmentRepository>();
        assignments.GetEmployeeIdsActiveInRangeAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<IReadOnlyCollection<Guid>?>(), Arg.Any<CancellationToken>())
            .Returns(assignedAtHorizon.ToList());
        assignments.GetListByEmployeesInRangeAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<IReadOnlyCollection<Guid>>().Where(groupOf.ContainsKey)
                .Select(id => new EmployeeAssignment(Guid.NewGuid(), null, id, groupOf[id], new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null)).ToList());

        // 组被删掉后就不在列表里，指向它的分配随之不算数
        var groups = Substitute.For<IAttendanceGroupRepository>();
        groups.GetListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<AttendanceGroup> { NewActiveGroup() });

        var employeeRepository = Substitute.For<IEmployeeRepository>();
        employeeRepository.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ci => employees.Where(e => ci.Arg<IReadOnlyCollection<Guid>>().Contains(e.Id)).ToList());

        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        schedules.GetCoverageAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<IReadOnlyCollection<Guid>>().Where(coverageByEmployee.ContainsKey).Select(id => coverageByEmployee[id]).ToList());

        var manager = new ScheduleHorizonManager(assignments, groups, schedules, employeeRepository, Substitute.For<ISettingProvider>());
        return (manager, schedules);
    }

    private static AttendanceGroup NewActiveGroup() => NewActiveGroup(ActiveGroupId);

    private static AttendanceGroup NewActiveGroup(Guid id)
        => new(id, null, "AG", "活跃组", WorkPattern.Weekly(Guid.NewGuid(), new[] { DayOfWeek.Sunday }), new[]
        {
            new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, null)
        });
}

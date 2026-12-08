using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using NSubstitute;
using Shouldly;
using Volo.Abp.Settings;
using Volo.Abp.Uow;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>月度项按当天有效的组版本取：核算方式看每一天的那一版，月报组名看周期末那天的那一版。</summary>
public class PeriodManager_Version_Tests
{
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly DateOnly October1 = new(2026, 10, 1);
    private static readonly DateOnly October31 = new(2026, 10, 31);
    private static readonly DateOnly MidOctober = new(2026, 10, 16);

    private static AttendanceGroup Group(string name = "G")
        => new(Guid.NewGuid(), null, "G", name, WorkPattern.Weekly(Guid.NewGuid(), new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }), Array.Empty<OvertimeRule>());

    private static void ChangeOn(AttendanceGroup group, DateOnly from, Func<AttendanceGroupRules, AttendanceGroupRules> first, Func<AttendanceGroupRules, AttendanceGroupRules> second)
    {
        var rules = group.CurrentRules();
        group.ReplaceTimeline(new List<(DateOnly?, AttendanceGroupRules)> { (null, first(rules)), (from, second(rules)) });
    }

    [Theory]
    [InlineData(SettlementMode.Manual, SettlementMode.System, SettlementMode.Manual)]
    [InlineData(SettlementMode.System, SettlementMode.Manual, SettlementMode.Manual)]
    [InlineData(SettlementMode.PresumedPresent, SettlementMode.System, SettlementMode.System)]
    [InlineData(SettlementMode.System, SettlementMode.PresumedPresent, SettlementMode.System)]
    public async Task Settlement_mode_uses_version_of_each_day(SettlementMode firstHalf, SettlementMode secondHalf, SettlementMode expected)
    {
        var group = Group();
        ChangeOn(group, MidOctober, r => r with { SettlementMode = firstHalf }, r => r with { SettlementMode = secondHalf });
        var groups = Substitute.For<IAttendanceGroupRepository>();
        groups.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<AttendanceGroup> { group });
        var schedules = Enumerable.Range(0, 31).Select(i => October1.AddDays(i))
            .Select(d => new EmployeeDaySchedule(Guid.NewGuid(), null, Emp, d,
                new ScheduleDecision(DayKind.ScheduledWorkday, group.Id, null, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, DateTime.MinValue, DateTime.MinValue)))
            .ToList();

        var modes = await Manager(groups).ResolveSettlementModesAsync(schedules);

        modes[Emp].ShouldBe(expected);
    }

    [Theory]
    [InlineData("2026-10-01", "2026-10-31", "旧名")]
    [InlineData("2026-11-01", "2026-11-30", "新名")]
    public async Task Group_name_in_report_is_period_end_version(string from, string to, string expected)
    {
        var group = Group();
        ChangeOn(group, new DateOnly(2026, 11, 1), r => r with { Name = "旧名" }, r => r with { Name = "新名" });
        var groups = Substitute.For<IAttendanceGroupRepository>();
        groups.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<AttendanceGroup> { group });
        var assignments = Substitute.For<IEmployeeAssignmentRepository>();
        assignments.GetListByEmployeesInRangeAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(new List<EmployeeAssignment> { new(Guid.NewGuid(), null, Emp, group.Id, October1, null, AssignmentSource.Manual, null) });

        var names = await new EmployeeGroupNameResolver(assignments, groups).ResolveAsync(new[] { Emp }, DateOnly.Parse(from), DateOnly.Parse(to));

        names[Emp].ShouldBe(expected);
    }

    private static PeriodManager Manager(IAttendanceGroupRepository groups)
        => new(Substitute.For<IAttendancePeriodRepository>(), Substitute.For<IEmployeeDayScheduleRepository>(), Substitute.For<IEmployeePeriodSummaryRepository>(),
            Substitute.For<IAttendanceDayRepository>(), Substitute.For<IRecalculationRunRepository>(), Substitute.For<ISettingProvider>(), Substitute.For<ITenantTimeZoneProvider>(),
            Substitute.For<IScheduleRegenerationQueue>(), groups, Substitute.For<ISettlementLock>(), Substitute.For<IEmployeeRepository>(), Substitute.For<IDepartmentRepository>(),
            new EmployeeGroupNameResolver(Substitute.For<IEmployeeAssignmentRepository>(), groups), Substitute.For<IPeriodCreationLock>(), Substitute.For<IUnitOfWorkManager>(), null!, null!);
}

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Schedule;

/// <summary>手工装配 ScheduleManager 的共用夹具：生成与探针两组用例吃的是同一套仓储替身，分开维护会悄悄跑偏。</summary>
internal static class ScheduleManagerFixture
{
    public static readonly Guid DayShiftId = Guid.NewGuid();
    public static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    // 周六，考勤组周模式下的周休日
    public static readonly DateOnly RestDay = new(2026, 5, 2);

    public sealed record Fixture(ScheduleManager Manager, IEmployeeDayScheduleRepository Schedules, IEmployeeRepository Employees);

    public static Fixture Build(
        IReadOnlyList<Employee> employees,
        IReadOnlyList<AttendanceGroup> groups,
        IReadOnlyList<EmployeeAssignment> assignments,
        IReadOnlyList<ScheduleOverride>? overrides = null,
        IEmployeeDayScheduleRepository? schedules = null,
        IReadOnlyList<ClosedRange>? closedRanges = null,
        int toleranceHours = 4,
        IReadOnlyList<Shift>? shiftCatalog = null,
        IReadOnlyDictionary<Guid, MatchEvidence>? matchEvidence = null,
        IReadOnlyList<HolidayCalendar>? calendarCatalog = null)
    {
        var assignmentRepository = Substitute.For<IEmployeeAssignmentRepository>();
        assignmentRepository.GetListByEmployeesInRangeAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(assignments.ToList());

        var overrideRepository = Substitute.For<IScheduleOverrideRepository>();
        overrideRepository.GetListInRangeAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(overrides?.ToList() ?? new List<ScheduleOverride>());

        var groupRepository = Substitute.For<IAttendanceGroupRepository>();
        groupRepository.GetListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(groups.ToList());

        // 与真实仓储一样只交出要的那些：生成端漏载某个班次或日历时，用例才会看见
        var catalog = shiftCatalog?.ToList() ?? new List<Shift> { NewDayShift() };
        var shifts = Substitute.For<IShiftRepository>();
        shifts.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ci => catalog.Where(s => ((IReadOnlyCollection<Guid>)ci[0]).Contains(s.Id)).ToList());

        var calendars = Substitute.For<IHolidayCalendarRepository>();
        calendars.GetActiveListByCodesAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(ci => (calendarCatalog ?? Array.Empty<HolidayCalendar>())
                .Where(c => ((IReadOnlyCollection<string>)ci[0]).Contains(c.Code) && c.Year == (int)ci[1]).ToList());
        calendars.FindDefaultAsync(Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns((HolidayCalendar?)null);

        var scheduleRepository = schedules ?? NewEmptyScheduleRepository();

        var employeeRepository = Substitute.For<IEmployeeRepository>();
        employeeRepository.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(employees.ToList());

        var settingProvider = Substitute.For<ISettingProvider>();
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleWindowToleranceHours).Returns(toleranceHours.ToString());

        var tenantTimeZone = Substitute.For<ITenantTimeZoneProvider>();
        tenantTimeZone.GetAsync().Returns(Tz);

        var closedPeriods = Substitute.For<IClosedPeriodGuard>();
        closedPeriods.GetClosedRangesAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>()).Returns(closedRanges?.ToList() ?? new List<ClosedRange>());

        // 地平线管理器吃的是同一批替身，生成路径经它取默认组与候选人，两边配置错开会让用例悄悄跑偏
        var horizon = new ScheduleHorizonManager(assignmentRepository, groupRepository, scheduleRepository, employeeRepository, settingProvider);

        // 没给证据时组都没配按打卡匹配，证据加载器不会被调用，只给它装上空替身；给了证据就由替身直接交出，不经仓储取卡
        var punches = Substitute.For<IPunchRecordRepository>();
        var loaderArgs = new object[] { punches, Substitute.For<ILeaveRequestRepository>(), Substitute.For<IOutingRequestRepository>(),
            Substitute.For<IBusinessTripRequestRepository>(), Substitute.For<IMakeupRequestRepository>(), Substitute.For<ICorrectionRepository>(),
            new CorrectionEffectResolver(punches), new MakeupCutoffCalendar(Substitute.For<IAttendancePeriodRepository>(), settingProvider, tenantTimeZone), tenantTimeZone };
        var loader = Substitute.For<ShiftMatchEvidenceLoader>(loaderArgs);
        loader.LoadAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(matchEvidence ?? new Dictionary<Guid, MatchEvidence>());
        var manager = new ScheduleManager(assignmentRepository, overrideRepository, groupRepository, shifts, calendars, scheduleRepository,
            employeeRepository, settingProvider, tenantTimeZone, closedPeriods, horizon, loader, Substitute.For<IScheduleGenerationLock>());
        // 手工 new 出来的领域服务没有走容器的属性注入，Logger、CurrentTenant 取值前必须补上，否则命中相应分支时会先炸在这里
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<ICurrentTenant>());
        var lazy = new AbpLazyServiceProvider(services.BuildServiceProvider());
        manager.LazyServiceProvider = lazy;
        horizon.LazyServiceProvider = lazy;

        return new Fixture(manager, scheduleRepository, employeeRepository);
    }

    /// <summary>真实仓储查不到行时返回空列表；裸替身返回 null 会让「库里一行排班都没有」这一最常见场景炸在 LINQ 里。</summary>
    private static IEmployeeDayScheduleRepository NewEmptyScheduleRepository()
    {
        var repository = Substitute.For<IEmployeeDayScheduleRepository>();
        repository.GetListByEmployeesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(new List<EmployeeDaySchedule>());
        return repository;
    }

    public static AttendanceGroup NewWeeklyGroup(Guid id, string code, string name)
        => new(id, null, code, name, WorkPattern.Weekly(DayShiftId, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }), StandardOvertimeRules());

    public static EmployeeAssignment NewAssignment(Guid employeeId, Guid groupId)
        => new(Guid.NewGuid(), null, employeeId, groupId, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null);

    public static Employee NewEmployee(Guid id) => new(id, null, "E-" + id.ToString("N")[..6]);

    public static Shift NewDayShift()
        => Shift.CreateFixed(DayShiftId, null, "DAY", "白班", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17.5)) }, 0, 0);

    public static OvertimeRule[] StandardOvertimeRules() => new[]
    {
        new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, null),
        new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, null),
        new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, null)
    };

    // 模拟 EF Core 物化实体时绕过工厂校验、直接把基准日写成 NULL 的损坏数据
    public static void CorruptAnchorDate(WorkPattern pattern)
    {
        var field = typeof(WorkPattern).GetField("<AnchorDate>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
        field.SetValue(pattern, null);
    }
}

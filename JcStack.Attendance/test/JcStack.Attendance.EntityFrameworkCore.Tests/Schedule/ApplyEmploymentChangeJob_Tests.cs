using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ApplyEmploymentChangeJob_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly EmploymentChangeRescheduler _rescheduler;
    private readonly ScheduleManager _scheduleManager;
    private readonly AttendanceDayManager _dayManager;
    private readonly PeriodManager _periodManager;
    private readonly IAttendancePeriodRepository _periods;
    private readonly IEmployeePeriodSummaryRepository _summaries;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeRepository _employees;
    private readonly IShiftRepository _shifts;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IEmployeeAssignmentRepository _assignments;

    private static readonly Guid Emp = AttendanceTestData.EmployeeAId;
    private static readonly DateOnly SeedFrom = new(2025, 12, 1), SeedTo = new(2026, 1, 31);
    private static readonly DateOnly LeaveDate = new(2025, 12, 9);

    public ApplyEmploymentChangeJob_Tests()
    {
        _rescheduler = GetRequiredService<EmploymentChangeRescheduler>();
        _scheduleManager = GetRequiredService<ScheduleManager>();
        _dayManager = GetRequiredService<AttendanceDayManager>();
        _periodManager = GetRequiredService<PeriodManager>();
        _periods = GetRequiredService<IAttendancePeriodRepository>();
        _summaries = GetRequiredService<IEmployeePeriodSummaryRepository>();
        _schedules = GetRequiredService<IEmployeeDayScheduleRepository>();
        _days = GetRequiredService<IAttendanceDayRepository>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _shifts = GetRequiredService<IShiftRepository>();
        _groups = GetRequiredService<IAttendanceGroupRepository>();
        _assignments = GetRequiredService<IEmployeeAssignmentRepository>();
    }

    /// <summary>12-01 起分配到周一至周六的固定班，排班生成到 01-31；一张打卡都没有，于是每个工作日都是旷工。</summary>
    private async Task SeedAsync()
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "FX4-" + Guid.NewGuid().ToString("N")[..6], "FX4",
            new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(11, 50, 0)), new CheckInSegment(1, new TimeSpan(13, 20, 0), new TimeSpan(17, 30, 0)) }, 0, 0);
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G-" + Guid.NewGuid().ToString("N")[..6], "G",
            WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Sunday }),
            new[]
            {
                new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null),
                new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null),
                new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null)
            });
        await WithUnitOfWorkAsync(async () =>
        {
            await _shifts.InsertAsync(shift);
            await _groups.InsertAsync(group);
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, SeedFrom, null, AssignmentSource.Manual, null));
        });
        await WithUnitOfWorkAsync(() => _scheduleManager.GenerateAsync(new[] { Emp }, SeedFrom, SeedTo));
        await WithUnitOfWorkAsync(() => _dayManager.CalculateEmployeeAsync(Emp, SeedFrom, SeedTo, null));
    }

    [Fact]
    public async Task Registering_A_Past_Leave_Date_Clears_Schedules_Days_And_The_Month_Report_Except_In_Closed_Periods()
    {
        await SeedAsync();
        var december = (await WithUnitOfWorkAsync(() => _periodManager.EnsurePeriodsAsync())).Find(p => p.Code == "2025-12")!;
        var january = (await WithUnitOfWorkAsync(() => _periodManager.EnsurePeriodsAsync())).Find(p => p.Code == "2026-01")!;
        await WithUnitOfWorkAsync(async () => await _periodManager.CloseAsync(await _periods.GetAsync(december.Id), null));
        await WithUnitOfWorkAsync(async () => await _periodManager.SummarizeAsync(await _periods.GetAsync(january.Id)));

        var closedTail = (From: LeaveDate.AddDays(1), To: december.DateTo);
        var closedSchedulesBefore = (await WithUnitOfWorkAsync(() => _schedules.GetListAsync(Emp, closedTail.From, closedTail.To))).Count;
        var closedDaysBefore = (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, closedTail.From, closedTail.To))).Count;
        var decemberAbsentBefore = (await WithUnitOfWorkAsync(() => _summaries.FindAsync(december.Id, Emp)))!.Figures.AbsentDays;
        closedSchedulesBefore.ShouldBeGreaterThan(0);
        closedDaysBefore.ShouldBeGreaterThan(0);
        decemberAbsentBefore.ShouldBeGreaterThan(0);
        (await WithUnitOfWorkAsync(() => _summaries.FindAsync(january.Id, Emp)))!.Figures.AbsentDays.ShouldBeGreaterThan(0);

        // 登记离职日期后 HR 不该再去点一次「重新核算」和「汇总」：一个作业里重排、重算、刷月报一次做完
        await WithUnitOfWorkAsync(async () =>
        {
            var employee = await _employees.GetAsync(Emp);
            var change = EmploymentChange.Capture(employee, x => x.Terminate(LeaveDate));
            await _employees.UpdateAsync(employee);
            await _rescheduler.RequestAsync(new[] { change });
        });

        (await WithUnitOfWorkAsync(() => _schedules.GetListAsync(Emp, january.DateFrom, january.DateTo))).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, january.DateFrom, january.DateTo))).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => _summaries.FindAsync(january.Id, Emp))).ShouldBeNull();

        // 封账周期一天都不改：12-10 起同样在离职日之后，但 12 月已封账
        (await WithUnitOfWorkAsync(() => _schedules.GetListAsync(Emp, closedTail.From, closedTail.To))).Count.ShouldBe(closedSchedulesBefore);
        (await WithUnitOfWorkAsync(() => _days.GetListAsync(Emp, closedTail.From, closedTail.To))).Count.ShouldBe(closedDaysBefore);
        (await WithUnitOfWorkAsync(() => _summaries.FindAsync(december.Id, Emp)))!.Figures.AbsentDays.ShouldBe(decemberAbsentBefore);
    }

    [Fact]
    public async Task Rehire_Keeps_Schedules_Before_The_Old_Leave_Date_And_Removes_Only_The_Gap()
    {
        await SeedAsync();
        // 12-09 离职、12-20 返聘：12-01～12-09 的排班保留，12-10～12-19 删除，12-20 起重新生成
        await WithUnitOfWorkAsync(async () =>
        {
            var e = await _employees.GetAsync(Emp);
            var change = EmploymentChange.Capture(e, x => x.Terminate(LeaveDate).Rehire(new DateOnly(2025, 12, 20)));
            await _employees.UpdateAsync(e, autoSave: true);
            await _rescheduler.RequestAsync(new[] { change });
        });

        var dates = (await WithUnitOfWorkAsync(() => _schedules.GetListAsync(Emp, SeedFrom, SeedTo))).Select(s => s.Date).ToHashSet();
        dates.ShouldContain(new DateOnly(2025, 12, 1));
        dates.ShouldContain(new DateOnly(2025, 12, 9));
        dates.ShouldNotContain(new DateOnly(2025, 12, 10));
        dates.ShouldNotContain(new DateOnly(2025, 12, 19));
        dates.ShouldContain(new DateOnly(2025, 12, 22));
    }
}

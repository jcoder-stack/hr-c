using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Import;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Guids;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class EmployeeAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeAppService _service;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IAttendanceDayRepository _days;
    private readonly PeriodManager _periodManager;
    private readonly IAttendancePeriodRepository _periods;
    private readonly IGuidGenerator _guidGenerator;

    public EmployeeAppService_Tests()
    {
        _service = GetRequiredService<IEmployeeAppService>();
        _employeeRepository = GetRequiredService<IEmployeeRepository>();
        _schedules = GetRequiredService<IEmployeeDayScheduleRepository>();
        _days = GetRequiredService<IAttendanceDayRepository>();
        _periodManager = GetRequiredService<PeriodManager>();
        _periods = GetRequiredService<IAttendancePeriodRepository>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    [Fact]
    public async Task Get_Returns_The_Department_Path_From_The_Root()
    {
        var roster = GetRequiredService<RosterImporter>();
        await using (var stream = File.OpenRead(FixturePaths.WeCom("roster.xlsx")))
        {
            var parsed = new WeComRosterFormat().Parse(new MiniExcelWeComFileReader(), stream);
            await WithUnitOfWorkAsync(() => roster.RunAsync(parsed, dryRun: false));
        }
        var u001 = await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRepository>().FindByExternalIdAsync(ExternalIdProvider.WeCom, "u001"));

        var dto = await _service.GetAsync(u001!.Id);

        dto.Departments.ShouldHaveSingleItem().Path.ShouldBe(new[] { "测试公司", "中心A", "部门B", "组C" });
        dto.DepartmentName.ShouldBe("中心A/部门B/组C");
        dto.Title.ShouldBe("测试工程师");
    }

    [Fact]
    public async Task Registering_The_Same_Leave_Date_Twice_Only_Enqueues_Once()
    {
        // OA 的离职流程回写与 HR 手点会落到同一个人同一天；再入队一次是把那段排班白删一遍再原样生成回来
        var employee = await SeedActiveEmployeeAsync();
        var leaveDate = (await GetTodayAsync()).AddDays(-10);

        using (var first = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            var dto = await _service.TerminateAsync(employee.Id, new TerminateEmployeeDto { LeaveDate = leaveDate });
            dto.LeaveDate.ShouldBe(leaveDate);
            dto.Status.ShouldBe(EmployeeStatus.Left);
            EnqueuedRegenerations(first).ShouldHaveSingleItem().From.ShouldBe(leaveDate.AddDays(1));
        }

        using var second = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        await _service.TerminateAsync(employee.Id, new TerminateEmployeeDto { LeaveDate = leaveDate });
        second.Captured.ShouldBeEmpty();
    }

    [Fact]
    public async Task Rehiring_Sets_The_New_Hire_Date_Clears_The_Leave_Date_Reschedules_And_Keeps_Both_Spans()
    {
        var employee = await SeedActiveEmployeeAsync();
        var today = await GetTodayAsync();
        await _service.TerminateAsync(employee.Id, new TerminateEmployeeDto { LeaveDate = today.AddDays(-30) });

        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            var dto = await _service.RehireAsync(employee.Id, new RehireEmployeeDto { HireDate = today.AddDays(-5) });
            dto.Status.ShouldBe(EmployeeStatus.Active);
            dto.LeaveDate.ShouldBeNull();
            dto.HireDate.ShouldBe(today.AddDays(-5));
            EnqueuedRegenerations(capture).ShouldHaveSingleItem();
        }

        var loaded = await _service.GetAsync(employee.Id);
        loaded.Employments.Count.ShouldBe(2);
        loaded.Employments[0].LeaveDate.ShouldBe(today.AddDays(-30));
        loaded.Employments[1].HireDate.ShouldBe(today.AddDays(-5));
        loaded.Employments[1].LeaveDate.ShouldBeNull();
    }

    [Fact]
    public async Task The_Preview_Counts_Days_In_A_Closed_Period_As_Unchanged_Instead_Of_Removed()
    {
        // 「登记了 6 月离职就能把 6 月的账改干净」是个误解，预览必须把封账那几天单独说出来
        var employee = await SeedActiveEmployeeAsync();
        var leaveDate = new DateOnly(2025, 12, 9);
        var closedDay = new DateOnly(2025, 12, 10);
        var openDay = new DateOnly(2026, 1, 20);
        await SeedScheduledAbsenceAsync(employee.Id, closedDay);
        await SeedScheduledAbsenceAsync(employee.Id, openDay);
        await CloseDecemberAsync();

        var preview = await _service.PreviewTerminationAsync(employee.Id, leaveDate);

        preview.ClosedDays.ShouldBe(1);
        preview.ClosedPeriodCodes.ShouldBe(new[] { "2025-12" });
        preview.SchedulesRemoved.ShouldBe(1);
        preview.AbsentDaysCleared.ShouldBe(1);
    }

    private async Task SeedScheduledAbsenceAsync(Guid employeeId, DateOnly date)
    {
        var midnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var day = new AttendanceDay(_guidGenerator.Create(), null, employeeId, date);
        day.Apply(new DayResult(DayFigures.Empty with { AbsentMinutes = 480, ScheduledMinutes = 480 },
                Array.Empty<SegmentOutcome>(), Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>()),
            1, DayKind.ScheduledWorkday, null, null, null, null, midnight);
        await WithUnitOfWorkAsync(async () =>
        {
            await _schedules.InsertAsync(new EmployeeDaySchedule(_guidGenerator.Create(), null, employeeId, date,
                new ScheduleDecision(DayKind.ScheduledWorkday, Guid.NewGuid(), null, AssignmentSource.Manual, ScheduleDecidedBy.Pattern,
                    midnight.AddHours(-8), midnight.AddHours(16))));
            await _days.InsertAsync(day);
        });
    }

    private async Task CloseDecemberAsync()
    {
        var december = (await WithUnitOfWorkAsync(() => _periodManager.EnsurePeriodsAsync())).Single(p => p.Code == "2025-12");
        await WithUnitOfWorkAsync(async () => await _periodManager.CloseAsync(await _periods.GetAsync(december.Id), null));
    }

    [Fact]
    public async Task Pay_Type_Is_Overwritten_And_Cleared_Through_The_Endpoint()
    {
        var employee = new Employee(_guidGenerator.Create(), null, "计薪员工").SetPayType(PayType.Hourly);
        await WithUnitOfWorkAsync(() => _employeeRepository.InsertAsync(employee, autoSave: true));

        await _service.SetPayTypeAsync(employee.Id, new SetEmployeePayTypeDto { PayType = PayType.Piece });
        (await _service.GetAsync(employee.Id)).PayType.ShouldBe(PayType.Piece);

        await _service.SetPayTypeAsync(employee.Id, new SetEmployeePayTypeDto { PayType = null });
        (await _service.GetAsync(employee.Id)).PayType.ShouldBeNull();
    }

    private async Task<Employee> SeedActiveEmployeeAsync()
    {
        var employee = new Employee(_guidGenerator.Create(), null, "在职员工");
        await _employeeRepository.InsertAsync(employee, autoSave: true);
        return employee;
    }

    private static List<ApplyEmploymentChangeArgs> EnqueuedRegenerations(ImmediateBackgroundJobManager.CaptureScope capture)
        => capture.Captured.Cast<ApplyEmploymentChangeArgs>().ToList();
}

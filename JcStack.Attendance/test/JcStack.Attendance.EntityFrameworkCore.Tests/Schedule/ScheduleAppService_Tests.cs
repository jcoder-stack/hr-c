using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settings;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Guids;
using Volo.Abp.SettingManagement;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class ScheduleAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IScheduleAppService _service;
    private readonly IScheduleOverrideAppService _overrideService;
    private readonly IShiftAppService _shifts;
    private readonly IAttendanceGroupAppService _groups;
    private readonly IEmployeeAssignmentAppService _assignments;
    private readonly IDepartmentRepository _departments;
    private readonly IEmployeeRepository _employees;
    private readonly IGuidGenerator _guidGenerator;

    public ScheduleAppService_Tests()
    {
        _service = GetRequiredService<IScheduleAppService>();
        _overrideService = GetRequiredService<IScheduleOverrideAppService>();
        _shifts = GetRequiredService<IShiftAppService>();
        _groups = GetRequiredService<IAttendanceGroupAppService>();
        _assignments = GetRequiredService<IEmployeeAssignmentAppService>();
        _departments = GetRequiredService<IDepartmentRepository>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    /// <summary>同部门、同考勤组，两名员工周一到周五上班、周末休息。</summary>
    private async Task<(Guid DepartmentId, Guid EmpA, Guid EmpB)> SeedDepartmentWithTwoAssignedEmployeesAsync()
    {
        var departmentId = _guidGenerator.Create();
        await _departments.InsertAsync(new Department(departmentId, "考勤表测试部"), autoSave: true);

        var empA = _guidGenerator.Create();
        var empB = _guidGenerator.Create();
        var employeeA = new Employee(empA, null, "员工A").SetDepartment(departmentId, "考勤表测试部", _guidGenerator.Create);
        var employeeB = new Employee(empB, null, "员工B").SetDepartment(departmentId, "考勤表测试部", _guidGenerator.Create);
        await _employees.InsertAsync(employeeA, autoSave: true);
        await _employees.InsertAsync(employeeB, autoSave: true);

        var shift = await CreateDayShiftAsync();
        var group = await CreateGroupAsync("AG-ROSTER", new WorkPatternDto
        {
            Type = WorkPatternType.Weekly,
            ShiftId = shift.Id,
            RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday }
        });
        await _assignments.CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = empA, AttendanceGroupId = group.Id, EffectiveDate = new DateOnly(2026, 1, 1) });
        await _assignments.CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = empB, AttendanceGroupId = group.Id, EffectiveDate = new DateOnly(2026, 1, 1) });

        return (departmentId, empA, empB);
    }

    private Task<ShiftDto> CreateDayShiftAsync() => _shifts.CreateAsync(new CreateUpdateShiftDto
    {
        Code = "DAY",
        Name = "白班",
        Type = ShiftType.Fixed,
        Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
    });

    private Task<ShiftDto> CreateNightShiftAsync() => _shifts.CreateAsync(new CreateUpdateShiftDto
    {
        Code = "NIGHT",
        Name = "夜班",
        Type = ShiftType.Fixed,
        Segments =
        {
            new() { Index = 0, Start = TimeSpan.FromHours(20), End = TimeSpan.FromHours(24) },
            new() { Index = 1, Start = TimeSpan.FromHours(28), End = TimeSpan.FromHours(32) }
        }
    });

    private Task<AttendanceGroupDto> CreateGroupAsync(string code, WorkPatternDto pattern) => _groups.CreateAsync(new CreateUpdateAttendanceGroupDto
    {
        Code = code,
        Name = code,
        WorkPattern = pattern,
        OvertimeRules =
        {
            new() { Category = DayKindCategory.Workday, Multiplier = 1.5m },
            new() { Category = DayKindCategory.RestDay, Multiplier = 2m },
            new() { Category = DayKindCategory.PublicHoliday, Multiplier = 3m }
        }
    });

    private Task AssignEmployeeAAsync(Guid groupId) => _assignments.CreateAsync(new CreateEmployeeAssignmentDto
    {
        EmployeeId = AttendanceTestData.EmployeeAId,
        AttendanceGroupId = groupId,
        EffectiveDate = new DateOnly(2026, 1, 1)
    });

    private async Task<Guid> SetupBigSmallWeekGroupAsync()
    {
        var d = (await CreateDayShiftAsync()).Id;
        var g = await CreateGroupAsync("AG-06", new WorkPatternDto
        {
            Type = WorkPatternType.AlternatingWeekly,
            ShiftId = d,
            RestDays = { DayOfWeek.Sunday },
            AltRestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday },
            AnchorDate = new DateOnly(2026, 3, 16)
        });
        await AssignEmployeeAAsync(g.Id);
        return g.Id;
    }

    private static GenerateScheduleInput RangeForA(DateOnly from, DateOnly to)
        => new() { EmployeeIds = { AttendanceTestData.EmployeeAId }, From = from, To = to };

    private async Task<List<EmployeeDayScheduleDto>> ListForAAsync(DateOnly from, DateOnly to)
        => (await _service.GetListAsync(new GetScheduleListInput { EmployeeId = AttendanceTestData.EmployeeAId, From = from, To = to })).Items.OrderBy(x => x.Date).ToList();

    [Fact]
    public async Task Should_Generate_Month_And_Mark_BigWeek_Saturday_As_Workday()
    {
        await SetupBigSmallWeekGroupAsync();
        var result = await _service.GenerateAsync(new GenerateScheduleInput
        {
            EmployeeIds = { AttendanceTestData.EmployeeAId },
            From = new DateOnly(2026, 3, 16),
            To = new DateOnly(2026, 3, 29)
        });
        result.DaysWritten.ShouldBe(14);

        var days = await _service.GetListAsync(new GetScheduleListInput
        {
            EmployeeId = AttendanceTestData.EmployeeAId,
            From = new DateOnly(2026, 3, 16),
            To = new DateOnly(2026, 3, 29)
        });
        days.Items.Single(x => x.Date == new DateOnly(2026, 3, 21)).Kind.ShouldBe(DayKind.ScheduledWorkday);
        days.Items.Single(x => x.Date == new DateOnly(2026, 3, 28)).Kind.ShouldBe(DayKind.RestDay);
        days.Items.Count(x => x.Kind == DayKind.ScheduledWorkday).ShouldBe(11);
    }

    [Fact]
    public async Task Generate_Should_Report_An_Empty_Default_Calendar_Without_Refusing()
    {
        await SetupBigSmallWeekGroupAsync();
        var range = RangeForA(new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 22));

        // 没有默认日历：排班照出，但要说出来。留空的日历会把法定假期排成普通工作日，
        // 而排出来的结果和配置正确时长得一模一样，不说就没人会发现
        var noCalendar = await _service.GenerateAsync(range);
        noCalendar.DaysWritten.ShouldBe(7);
        noCalendar.EmptyDefaultCalendarYears.ShouldBe([2026]);

        var calendars = GetRequiredService<IHolidayCalendarAppService>();
        var cal = await calendars.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "DEFAULT", Year = 2026, Name = "2026" });
        await calendars.SetDefaultAsync(cal.Id);

        // 建了默认日历但一条条目都没有，和没建一样危险
        (await _service.GenerateAsync(range)).EmptyDefaultCalendarYears.ShouldBe([2026]);

        await calendars.ReplaceEntriesAsync(cal.Id, new ReplaceHolidayEntriesDto
        {
            Entries = { new HolidayEntryDto { Date = new DateOnly(2026, 3, 18), Type = HolidayEntryType.Public, Description = "测试假" } }
        });
        (await _service.GenerateAsync(range)).EmptyDefaultCalendarYears.ShouldBeEmpty();
    }

    [Fact]
    public async Task Regenerate_Should_Bump_Version_Only_When_Changed()
    {
        var groupId = await SetupBigSmallWeekGroupAsync();
        var range = new GenerateScheduleInput
        {
            EmployeeIds = { AttendanceTestData.EmployeeAId },
            From = new DateOnly(2026, 3, 16),
            To = new DateOnly(2026, 3, 22)
        };
        await _service.GenerateAsync(range);
        (await _service.GenerateAsync(range)).DaysChanged.ShouldBe(0);

        await GetRequiredService<IScheduleOverrideAppService>().CreateBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.AttendanceGroup,
            TargetIds = { groupId },
            From = new DateOnly(2026, 3, 21),
            To = new DateOnly(2026, 3, 21),
            Kind = ScheduleOverrideKind.RestDay
        });

        var overriddenDate = new DateOnly(2026, 3, 21);
        var days = (await _service.GetListAsync(new GetScheduleListInput
        {
            EmployeeId = AttendanceTestData.EmployeeAId,
            From = range.From!.Value,
            To = range.To!.Value
        })).Items;

        var day = days.Single(x => x.Date == overriddenDate);
        day.Kind.ShouldBe(DayKind.RestDay);
        day.Version.ShouldBe(2);
        day.DecidedBy.ShouldBe(ScheduleDecidedBy.GroupOverride);
        days.Where(x => x.Date != overriddenDate).ShouldAllBe(x => x.Version == 1);

        // 覆盖写入时已自动重排，重复生成不应再次改变
        (await _service.GenerateAsync(range)).DaysChanged.ShouldBe(0);
    }

    [Fact]
    public async Task Left_Employee_Keeps_Rows_Until_LeaveDate()
    {
        await SetupBigSmallWeekGroupAsync();
        var employees = GetRequiredService<IEmployeeRepository>();
        var zhang = await employees.GetAsync(AttendanceTestData.EmployeeAId);
        zhang.Terminate(new DateOnly(2026, 3, 31));
        await employees.UpdateAsync(zhang, autoSave: true);

        var result = await _service.GenerateAsync(RangeForA(new DateOnly(2026, 3, 25), new DateOnly(2026, 4, 5)));

        result.DaysWritten.ShouldBe(7);
        var rows = await ListForAAsync(new DateOnly(2026, 3, 25), new DateOnly(2026, 4, 5));
        rows.Max(x => x.Date).ShouldBe(new DateOnly(2026, 3, 31));
    }

    [Fact]
    public async Task Rest_Day_After_Night_Shift_Yields_Window_To_Night_Shift_End()
    {
        var night = await CreateNightShiftAsync();
        var g = await CreateGroupAsync("AG-NIGHT", new WorkPatternDto
        {
            Type = WorkPatternType.Cycle,
            Sequence = { night.Id, null },
            AnchorDate = new DateOnly(2026, 3, 16)
        });
        await AssignEmployeeAAsync(g.Id);

        await _service.GenerateAsync(RangeForA(new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 17)));

        var rows = await ListForAAsync(new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 17));
        rows[0].Kind.ShouldBe(DayKind.ScheduledWorkday);
        rows[1].Kind.ShouldBe(DayKind.RestDay);
        // 夜班末段 08:00 + 容差 4h = 次日 12:00（Asia/Shanghai）= 04:00 UTC；休息日窗口从此刻开始
        rows[0].WindowEndUtc.ShouldBe(new DateTime(2026, 3, 17, 4, 0, 0));
        rows[1].WindowStartUtc.ShouldBe(rows[0].WindowEndUtc);
    }

    [Fact]
    public async Task Deactivating_A_Group_Used_Only_In_The_Past_Keeps_Its_Historical_Schedule()
    {
        // B12：停用只在历史月份用过的组，把那几个月整段重排一次，排班行被一条不剩地删掉（实测 daysRemoved=4522）
        var shift = await CreateDayShiftAsync();
        var group = await CreateGroupAsync("AG-HIST", new WorkPatternDto
        {
            Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday }
        });
        var from = new DateOnly(2025, 6, 1); var to = new DateOnly(2025, 6, 30);
        await _assignments.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = group.Id, EffectiveDate = from, ExpiryDate = to
        });
        (await _service.GenerateAsync(RangeForA(from, to))).DaysWritten.ShouldBe(30);

        // 分配已在去年到期，停用不被拒绝
        await _groups.DeactivateAsync(group.Id);
        var regenerated = await _service.GenerateAsync(RangeForA(from, to));

        regenerated.DaysRemoved.ShouldBe(0);
        (await ListForAAsync(from, to)).Count.ShouldBe(30);
    }

    [Fact]
    public async Task Unassigned_Employee_Falls_Back_To_Default_Group()
    {
        var groupId = await SetupBigSmallWeekGroupAsync();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.DefaultAttendanceGroupId, groupId.ToString());

        var result = await _service.GenerateAsync(new GenerateScheduleInput
        {
            EmployeeIds = { AttendanceTestData.EmployeeBId },
            From = new DateOnly(2026, 3, 16),
            To = new DateOnly(2026, 3, 22)
        });

        result.DaysWritten.ShouldBe(7);
        var rows = (await _service.GetListAsync(new GetScheduleListInput { EmployeeId = AttendanceTestData.EmployeeBId, From = new DateOnly(2026, 3, 16), To = new DateOnly(2026, 3, 22) })).Items;
        rows.ShouldAllBe(x => x.AssignmentSource == AssignmentSource.DefaultGroup && x.AttendanceGroupId == groupId);
    }

    /// <summary>封账保护属于生成本身而非某条调用路径：手工生成也不得改写封账月份；跳过按天判断，夹在两个封账月之间的重开月照常生成。</summary>
    [Fact]
    public async Task Generate_Skips_Closed_Months_And_Still_Fills_The_Reopened_Month_Between_Them()
    {
        await SeedPeriodAsync("2026-01", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), reopen: false);
        await SeedPeriodAsync("2026-02", new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28), reopen: true);
        await SeedPeriodAsync("2026-03", new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), reopen: false);
        await SetupBigSmallWeekGroupAsync();

        var result = await _service.GenerateAsync(RangeForA(new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 31)));

        result.DaysSkipped.ShouldBe(62);
        var rows = await ListForAAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 31));
        rows.Count.ShouldBe(28);
        rows.ShouldAllBe(x => x.Date.Month == 2);
    }

    private async Task SeedPeriodAsync(string code, DateOnly from, DateOnly to, bool reopen)
    {
        var period = new Settlement.AttendancePeriod(_guidGenerator.Create(), null, code, from, to);
        period.Close(null, new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc), 480);
        if (reopen) period.Reopen(null, "补录", new DateTime(2026, 1, 11, 0, 0, 0, DateTimeKind.Utc));
        await GetRequiredService<Settlement.IAttendancePeriodRepository>().InsertAsync(period, autoSave: true);
    }

    /// <summary>视图里还在职过的人照样列出（离职前的日子要能看、能改），视图开始前就离职的人不列。</summary>
    [Theory]
    [InlineData("2026-06-01", true)]   // 06-05 离职，视图 06-01 起：列出
    [InlineData("2026-06-08", false)]  // 视图开始前已离职：不列
    public async Task GetRoster_Lists_Who_Left_During_The_View_But_Not_Who_Left_Before_It(string viewFrom, bool listed)
    {
        var (dept, empA, empB) = await SeedDepartmentWithTwoAssignedEmployeesAsync();
        var employees = GetRequiredService<IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var b = await employees.GetAsync(empB);
            await employees.UpdateAsync(b.CorrectHireDate(new DateOnly(2026, 1, 1)).Terminate(new DateOnly(2026, 6, 5)));
        });
        var from = DateOnly.Parse(viewFrom);

        var roster = await _service.GetRosterAsync(new GetRosterInput { DepartmentId = dept, From = from, To = from.AddDays(13) });

        roster.Employees.Select(e => e.Id).Contains(empB).ShouldBe(listed);
        roster.Employees.Select(e => e.Id).ShouldContain(empA);
        // 离职日之后标成不在职，排班表不把这些天算作「还没生成」
        if (listed) roster.Employees.Single(e => e.Id == empB).InactiveDates.ShouldBe(Enumerable.Range(6, 9).Select(d => new DateOnly(2026, 6, d)));
    }

    [Fact]
    public async Task GetRoster_Returns_Rows_Days_And_Overrides_For_A_Department_Within_A_Bounded_Range()
    {
        var (dept, empA, empB) = await SeedDepartmentWithTwoAssignedEmployeesAsync();
        var from = new DateOnly(2026, 6, 1); var to = new DateOnly(2026, 6, 14);
        await _service.GenerateAsync(new GenerateScheduleInput { From = from, To = to });
        await _overrideService.CreateBatchAsync(new BatchScheduleOverrideDto { Scope = ScheduleOverrideScope.Employee, TargetIds = { empA }, From = from, To = from, Kind = ScheduleOverrideKind.RestDay });

        var roster = await _service.GetRosterAsync(new GetRosterInput { DepartmentId = dept, From = from, To = to });

        roster.Employees.Select(e => e.Id).ShouldBe(new[] { empA, empB }, ignoreOrder: true);
        roster.Days.Count.ShouldBe(28);
        roster.Overrides.ShouldHaveSingleItem().TargetId.ShouldBe(empA);
        roster.Days.Single(d => d.EmployeeId == empA && d.Date == from).DecidedBy.ShouldBe(ScheduleDecidedBy.EmployeeOverride);

        // 按人找：不给部门也能找，只回这个人
        var one = await _service.GetRosterAsync(new GetRosterInput { Filter = "员工B", From = from, To = to });
        one.Employees.ShouldHaveSingleItem().Id.ShouldBe(empB);
        one.Days.ShouldAllBe(d => d.EmployeeId == empB);

        (await Should.ThrowAsync<BusinessException>(() => _service.GetRosterAsync(new GetRosterInput { DepartmentId = dept, From = from, To = from.AddDays(62) })))
            .Code.ShouldBe(AttendanceErrorCodes.RosterRangeTooLarge);
        (await Should.ThrowAsync<BusinessException>(() => _service.GetRosterAsync(new GetRosterInput { From = from, To = from })))
            .Code.ShouldBe(AttendanceErrorCodes.RosterTargetRequired);
    }

    [Fact]
    public async Task Horizon_Windows_Exclude_A_Legacy_Leaver_Without_A_Leave_Date()
    {
        // 存量库里「离职却无离职日期」的行算不出窗口终点，只能整体剔除，否则会被当成还在职一直排下去
        await SetupBigSmallWeekGroupAsync();
        Task<List<EmployeeScheduleWindow>> WindowsAsync() => WithUnitOfWorkAsync(() => GetRequiredService<ScheduleHorizonManager>()
            .GetHorizonWindowsAsync(new DateOnly(2026, 3, 1), new DateOnly(2026, 5, 31), default));
        (await WindowsAsync()).ShouldContain(w => w.EmployeeId == AttendanceTestData.EmployeeAId);

        await MarkLeftWithoutLeaveDateAsync(AttendanceTestData.EmployeeAId);

        (await WindowsAsync()).ShouldNotContain(w => w.EmployeeId == AttendanceTestData.EmployeeAId);
    }
}

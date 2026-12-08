using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Calculation;

/// <summary>
/// 硬约束：日核算、异常与月度汇总的数字不读部门，部门只影响筛选/显示与「部门规则 → 考勤组」的分配来源。
/// 同一名员工从单部门变为多部门（不引入新规则，或新规则指向同一考勤组、同优先级）不应改变任何核算结果。
/// </summary>
public class MultiDepartmentInvariance_Tests : AttendanceEntityFrameworkCoreTestBase
{
    // 测试时钟冻结在 2026-01-15（见 AttendanceEntityFrameworkCoreTestModule）；打卡归属窗口没关闭的日子核算会被跳过，
    // 周期必须落在冻结时钟之前，所以不能直接拿 punch.xlsx 里 2026-08 的企微导出日期，改为直接造打卡记录。
    private static readonly DateOnly PeriodFrom = new(2025, 12, 1);
    private static readonly DateOnly PeriodTo = new(2025, 12, 31);
    private static readonly DateOnly RuleEffective = new(2025, 11, 1);
    private static readonly DateOnly PunchedDay = new(2025, 12, 1);
    private const string PeriodCode = "2025-12";

    private readonly IPeriodAppService _periods;
    private readonly IScheduleAppService _schedules;
    private readonly IAssignmentRuleRepository _ruleRepo;
    private readonly AssignmentRuleExpander _expander;
    private readonly IDepartmentRepository _departmentRepo;
    private readonly IEmployeeRepository _employeeRepo;
    private readonly IPunchRecordRepository _punchRepo;
    private readonly IAttendanceDayRepository _dayRepo;
    private readonly IEmployeePeriodSummaryRepository _summaryRepo;
    private readonly IAttendancePeriodRepository _periodRepo;

    public MultiDepartmentInvariance_Tests()
    {
        _periods = GetRequiredService<IPeriodAppService>();
        _schedules = GetRequiredService<IScheduleAppService>();
        _ruleRepo = GetRequiredService<IAssignmentRuleRepository>();
        _expander = GetRequiredService<AssignmentRuleExpander>();
        _departmentRepo = GetRequiredService<IDepartmentRepository>();
        _employeeRepo = GetRequiredService<IEmployeeRepository>();
        _punchRepo = GetRequiredService<IPunchRecordRepository>();
        _dayRepo = GetRequiredService<IAttendanceDayRepository>();
        _summaryRepo = GetRequiredService<IEmployeePeriodSummaryRepository>();
        _periodRepo = GetRequiredService<IAttendancePeriodRepository>();
    }

    [Fact]
    public async Task Moving_An_Employee_From_One_Department_To_Several_In_The_Same_Group_Leaves_Every_Figure_Unchanged()
    {
        var groupId = await CreateAttendanceGroupAsync("MDI-G");
        var (deptA, deptB) = await CreateDepartmentsAsync();
        var employeeId = await SeedEmployeeAsync("u001", deptA);
        await CreateAndExpandRuleAsync(deptA, groupId);
        await SeedPunchesAsync(employeeId);

        var (daysOnlyA, summaryOnlyA) = await RecalculateAndCaptureAsync(employeeId);
        // 断言前先确认这遍确实算出了非零数字：否则三遍比较的是全零，测不出部门被读到
        daysOnlyA.ShouldNotBeEmpty();
        daysOnlyA.Any(d => d.Figures.TotalWorkMinutes > 0).ShouldBeTrue();   // 12-01 有打卡
        daysOnlyA.Any(d => d.Figures.AbsentMinutes > 0).ShouldBeTrue();     // 其余工作日没打卡，判旷工
        summaryOnlyA.CalculatedDays.ShouldBeGreaterThan(0);

        // 第二遍：同一员工加入部门 B，B 下没有任何规则
        await SetEmployeeDepartmentsAsync(employeeId, deptA, deptB);
        var (daysAB, summaryAB) = await RecalculateAndCaptureAsync(employeeId);

        AssertDaysEqual(daysOnlyA, daysAB);
        summaryAB.ShouldBe(summaryOnlyA);

        // 第三遍：B 上建一条指向同一考勤组、同优先级的规则
        await CreateAndExpandRuleAsync(deptB, groupId, priority: 0);
        var (daysWithRuleOnB, summaryWithRuleOnB) = await RecalculateAndCaptureAsync(employeeId);

        AssertDaysEqual(daysOnlyA, daysWithRuleOnB);
        summaryWithRuleOnB.ShouldBe(summaryOnlyA);
    }

    private async Task<(Guid A, Guid B)> CreateDepartmentsAsync()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            await _departmentRepo.InsertAsync(new Department(a, "部门A"), autoSave: true);
            await _departmentRepo.InsertAsync(new Department(b, "部门B"), autoSave: true);
        });
        return (a, b);
    }

    private async Task<Guid> SeedEmployeeAsync(string account, Guid departmentId)
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, account);
        var employee = (await WithUnitOfWorkAsync(() => _employeeRepo.FindByExternalIdAsync(ExternalIdProvider.WeCom, account)))!;
        await SetEmployeeDepartmentsAsync(employee.Id, departmentId);
        return employee.Id;
    }

    private Task SetEmployeeDepartmentsAsync(Guid employeeId, params Guid[] departmentIds) => WithUnitOfWorkAsync(async () =>
    {
        var employee = await _employeeRepo.GetAsync(employeeId);
        employee.SetDepartments(departmentIds.Select(id => (id, "")).ToList(), Guid.NewGuid);
        await _employeeRepo.UpdateAsync(employee);
    });

    private async Task<AssignmentRule> CreateAndExpandRuleAsync(Guid departmentId, Guid groupId, int priority = 0)
    {
        var rule = AssignmentRule.ForDepartment(Guid.NewGuid(), null, groupId, departmentId, includeSubDepartments: false, RuleEffective, null, priority);
        await WithUnitOfWorkAsync(() => _ruleRepo.InsertAsync(rule, autoSave: true));
        // 测试时钟冻结在 2026-01-15；不传 asOf 展开只会从今天起生效，覆盖不到 12 月，所以显式从规则生效日展开
        await WithUnitOfWorkAsync(() => _expander.ExpandAsync(rule, RuleEffective));
        return rule;
    }

    private async Task<Guid> CreateAttendanceGroupAsync(string code)
    {
        var shifts = GetRequiredService<IShiftAppService>();
        var groups = GetRequiredService<IAttendanceGroupAppService>();
        var shift = await shifts.CreateAsync(new CreateUpdateShiftDto
        {
            Code = code + "-ST", Name = code, Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } },
            LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await groups.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = code, Name = code, MakeupDeadlineHours = 72,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Saturday, DayOfWeek.Sunday } },
            OvertimeRules =
            {
                new() { Category = DayKindCategory.Workday, Multiplier = 1m },
                new() { Category = DayKindCategory.RestDay, Multiplier = 1m },
                new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m }
            }
        });
        return group.Id;
    }

    /// <summary>只给 12-01 打卡，其余工作日空白：同时覆盖「有打卡的正常日」与「没打卡的旷工日」两类 Figures。UTC = 本地 - 8h。</summary>
    private Task SeedPunchesAsync(Guid employeeId) => WithUnitOfWorkAsync(async () =>
    {
        await _punchRepo.InsertAsync(new PunchRecord(Guid.NewGuid(), null, employeeId, PunchedDay.ToDateTime(new TimeOnly(0, 0), DateTimeKind.Utc), PunchSource.WeCom, PunchKind.Normal, "u001|in", null, null));
        await _punchRepo.InsertAsync(new PunchRecord(Guid.NewGuid(), null, employeeId, PunchedDay.ToDateTime(new TimeOnly(9, 30), DateTimeKind.Utc), PunchSource.WeCom, PunchKind.Normal, "u001|out", null, null));
    });

    private async Task<(List<AttendanceDay> Days, SummaryFigures Summary)> RecalculateAndCaptureAsync(Guid employeeId)
    {
        await _schedules.GenerateAsync(new GenerateScheduleInput { EmployeeIds = { employeeId }, From = PeriodFrom, To = PeriodTo });
        await _periods.RecalculateAsync(PeriodCode, new RecalculatePeriodInput { EmployeeIds = new List<Guid> { employeeId } });
        await _periods.SummarizeAsync(PeriodCode);

        var days = await WithUnitOfWorkAsync(() => _dayRepo.GetListAsync(employeeId, PeriodFrom, PeriodTo));
        var period = (await WithUnitOfWorkAsync(() => _periodRepo.FindByCodeAsync(PeriodCode)))!;
        var summary = (await WithUnitOfWorkAsync(() => _summaryRepo.FindAsync(period.Id, employeeId)))!;
        return (days.OrderBy(d => d.Date).ToList(), summary.Figures);
    }

    private static void AssertDaysEqual(List<AttendanceDay> expected, List<AttendanceDay> actual)
    {
        actual.Select(d => d.Date).ShouldBe(expected.Select(d => d.Date));
        for (var i = 0; i < expected.Count; i++)
        {
            actual[i].Figures.ShouldBe(expected[i].Figures);
            actual[i].HasRawFigures.ShouldBe(expected[i].HasRawFigures);
            if (expected[i].HasRawFigures) actual[i].RawFigures.ShouldBe(expected[i].RawFigures);
        }
    }
}

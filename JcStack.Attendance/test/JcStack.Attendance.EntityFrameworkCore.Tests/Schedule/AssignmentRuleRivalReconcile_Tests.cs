using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

/// <summary>同一部门上两条规则：高优先级的管着 X。改动高的那条让 X 不再归它时，低的那条要当场把 X 接回去，而不是等下一次导入或日常对账。</summary>
public class AssignmentRuleRivalReconcile_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly RuleStart = new(2026, 1, 1);
    private static readonly DateOnly Today = new(2026, 1, 15);

    private readonly IAssignmentRuleAppService _service;
    private readonly IEmployeeAssignmentRepository _assignmentRepo;
    private readonly IDepartmentRepository _departmentRepo;
    private readonly IEmployeeRepository _employeeRepo;
    private readonly IAttendanceGroupAppService _groupAppService;
    private readonly IShiftAppService _shiftAppService;

    private readonly Guid _dept = Guid.NewGuid();
    private readonly Guid _elsewhere = Guid.NewGuid();
    private readonly Guid _x = Guid.NewGuid();

    public AssignmentRuleRivalReconcile_Tests()
    {
        _service = GetRequiredService<IAssignmentRuleAppService>();
        _assignmentRepo = GetRequiredService<IEmployeeAssignmentRepository>();
        _departmentRepo = GetRequiredService<IDepartmentRepository>();
        _employeeRepo = GetRequiredService<IEmployeeRepository>();
        _groupAppService = GetRequiredService<IAttendanceGroupAppService>();
        _shiftAppService = GetRequiredService<IShiftAppService>();
    }

    private async Task<Guid> CreateGroupAsync(string code)
    {
        var shift = await _shiftAppService.CreateAsync(new CreateUpdateShiftDto
        {
            Code = code + "-ST", Name = code, Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await _groupAppService.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = code, Name = code,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Saturday, DayOfWeek.Sunday } },
            OvertimeRules =
            {
                new() { Category = DayKindCategory.Workday, Multiplier = 1.5m },
                new() { Category = DayKindCategory.RestDay, Multiplier = 2m },
                new() { Category = DayKindCategory.PublicHoliday, Multiplier = 3m }
            }
        });
        return group.Id;
    }

    private static CreateUpdateAssignmentRuleDto Input(Guid departmentId, Guid groupId, int priority) => new()
    {
        DepartmentId = departmentId, AttendanceGroupId = groupId, Priority = priority, EffectiveDate = RuleStart
    };

    /// <summary>X 没有登记入职日：只看对手接手，不牵出新人回填。</summary>
    private async Task<(Guid LowGroup, AssignmentRuleDto Low, AssignmentRuleDto High, CreateUpdateAssignmentRuleDto HighInput)> GivenHighRuleGoverningXAsync()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            await _departmentRepo.InsertAsync(new Department(_dept, "对手部"), autoSave: true);
            await _departmentRepo.InsertAsync(new Department(_elsewhere, "别处"), autoSave: true);
            var x = new Employee(_x, null, "员工X");
            x.SetDepartment(_dept, "对手部", Guid.NewGuid);
            await _employeeRepo.InsertAsync(x, autoSave: true);
        });
        var lowGroup = await CreateGroupAsync("RIVAL-LOW");
        var highGroup = await CreateGroupAsync("RIVAL-HIGH");
        var low = await _service.CreateAsync(Input(_dept, lowGroup, priority: 0));
        var highInput = Input(_dept, highGroup, priority: 1);
        var high = await _service.CreateAsync(highInput);

        var held = (await _assignmentRepo.GetListByEmployeeAsync(_x)).Where(a => a.Overlaps(Today, null)).ShouldHaveSingleItem();
        held.RuleId.ShouldBe(high.Id);
        return (lowGroup, low, high, highInput);
    }

    private async Task ShouldBeHeldByFromTodayAsync(Guid ruleId)
    {
        var current = (await _assignmentRepo.GetListByEmployeeAsync(_x)).Where(a => a.Overlaps(Today, null)).ShouldHaveSingleItem();
        current.RuleId.ShouldBe(ruleId);
        current.EffectiveDate.ShouldBe(Today);
    }

    private void ShouldListTakeOver(ExpansionPlanDto plan, Guid lowGroup)
        => plan.Changes.ShouldContain(c => c.EmployeeId == _x && c.Kind == PlannedChangeKind.Create && c.ToGroupId == lowGroup && c.From == Today);

    [Fact]
    public async Task Deleting_The_Winning_Rule_Hands_The_Employee_To_The_Rival_At_Once()
    {
        var (lowGroup, low, high, _) = await GivenHighRuleGoverningXAsync();

        ShouldListTakeOver(await _service.PreviewDeleteAsync(high.Id), lowGroup);
        await _service.DeleteAsync(high.Id);

        await ShouldBeHeldByFromTodayAsync(low.Id);
    }

    [Fact]
    public async Task Excluding_Someone_From_The_Winning_Rule_Hands_Them_To_The_Rival_At_Once()
    {
        var (lowGroup, low, high, _) = await GivenHighRuleGoverningXAsync();

        ShouldListTakeOver(await _service.PreviewAddExclusionAsync(high.Id, new RuleExclusionDto { EmployeeId = _x }), lowGroup);
        await _service.AddExclusionAsync(high.Id, new RuleExclusionDto { EmployeeId = _x });

        await ShouldBeHeldByFromTodayAsync(low.Id);
    }

    [Fact]
    public async Task Moving_The_Winning_Rule_Elsewhere_Hands_The_Employee_To_The_Rival_At_Once()
    {
        var (lowGroup, low, high, highInput) = await GivenHighRuleGoverningXAsync();
        highInput.DepartmentId = _elsewhere;

        var preview = new PreviewAssignmentRuleDto
        {
            Id = high.Id, DepartmentId = _elsewhere, AttendanceGroupId = highInput.AttendanceGroupId, Priority = highInput.Priority, EffectiveDate = highInput.EffectiveDate
        };
        ShouldListTakeOver(await _service.PreviewSaveAsync(preview), lowGroup);
        await _service.UpdateAsync(high.Id, highInput);

        await ShouldBeHeldByFromTodayAsync(low.Id);
    }

    [Fact]
    public async Task Saving_A_Rule_Unchanged_Changes_Nothing()
    {
        var (_, _, high, highInput) = await GivenHighRuleGoverningXAsync();

        var saved = await _service.UpdateAsync(high.Id, highInput);

        saved.LastExpansion.ShouldNotBeNull().Changes.ShouldBeEmpty();
    }
}

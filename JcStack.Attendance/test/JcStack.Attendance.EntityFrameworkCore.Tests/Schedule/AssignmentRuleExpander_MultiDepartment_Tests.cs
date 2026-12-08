using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settlement;
using Shouldly;
using Volo.Abp.Guids;
using Xunit;

namespace JcStack.Attendance.Schedule;

/// <summary>部门树：研发中心 ⊃ DQA部；检测中心是另一条分支。X 同时在 DQA部 与检测中心，Y 只在 DQA部。</summary>
public class AssignmentRuleExpander_MultiDepartment_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly RuleStart = new(2026, 1, 1);

    private readonly AssignmentRuleExpander _expander;
    private readonly IAssignmentRuleRepository _ruleRepo;
    private readonly IEmployeeAssignmentRepository _assignmentRepo;
    private readonly IDepartmentRepository _departmentRepo;
    private readonly IEmployeeRepository _employeeRepo;
    private readonly IAssignmentRuleAppService _ruleAppService;
    private readonly IAttendanceGroupAppService _groupAppService;
    private readonly IShiftAppService _shiftAppService;
    private readonly IAttendanceGroupRepository _groupRepo;
    private readonly SetupIssueFinder _setupIssues;
    private readonly IEmployeeAssignmentAppService _assignmentAppService;
    private readonly IGuidGenerator _guidGenerator;

    private readonly Guid _center = Guid.NewGuid();
    private readonly Guid _dqa = Guid.NewGuid();
    private readonly Guid _lab = Guid.NewGuid();
    private readonly Guid _x = Guid.NewGuid();
    private readonly Guid _y = Guid.NewGuid();

    public AssignmentRuleExpander_MultiDepartment_Tests()
    {
        _expander = GetRequiredService<AssignmentRuleExpander>();
        _ruleRepo = GetRequiredService<IAssignmentRuleRepository>();
        _assignmentRepo = GetRequiredService<IEmployeeAssignmentRepository>();
        _departmentRepo = GetRequiredService<IDepartmentRepository>();
        _employeeRepo = GetRequiredService<IEmployeeRepository>();
        _ruleAppService = GetRequiredService<IAssignmentRuleAppService>();
        _groupAppService = GetRequiredService<IAttendanceGroupAppService>();
        _shiftAppService = GetRequiredService<IShiftAppService>();
        _groupRepo = GetRequiredService<IAttendanceGroupRepository>();
        _setupIssues = GetRequiredService<SetupIssueFinder>();
        _assignmentAppService = GetRequiredService<IEmployeeAssignmentAppService>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    private async Task GivenTreeAsync()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            await _departmentRepo.InsertAsync(new Department(_center, "研发中心"), autoSave: true);
            await _departmentRepo.InsertAsync(new Department(_dqa, "DQA部", _center), autoSave: true);
            await _departmentRepo.InsertAsync(new Department(_lab, "检测中心"), autoSave: true);

            var x = new Employee(_x, null, "员工X");
            x.SetDepartments(new[] { (_dqa, "DQA部"), (_lab, "检测中心") }, Guid.NewGuid);
            await _employeeRepo.InsertAsync(x, autoSave: true);
            var y = new Employee(_y, null, "员工Y");
            y.SetDepartments(new[] { (_dqa, "DQA部") }, Guid.NewGuid);
            await _employeeRepo.InsertAsync(y, autoSave: true);
        });
    }

    private async Task<AssignmentRule> RuleAsync(Guid departmentId, Guid groupId, bool includeSub = false, int priority = 0, Guid? id = null, DateOnly? effective = null)
    {
        var rule = AssignmentRule.ForDepartment(id ?? _guidGenerator.Create(), null, groupId, departmentId, includeSub, effective ?? RuleStart, null, priority);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        return rule;
    }

    private async Task<Guid> GroupAsync(string code)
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

    private async Task<List<EmployeeAssignment>> DepartmentAssignmentsOfAsync(Guid employeeId)
        => (await _assignmentRepo.GetListByEmployeeAsync(employeeId)).Where(a => a.Source == AssignmentSource.DepartmentRule).ToList();

    [Fact]
    public async Task Two_Branches_At_The_Same_Priority_Pointing_At_Different_Groups_Leave_The_Shared_Employee_Unassigned()
    {
        await GivenTreeAsync();
        var groupOne = Guid.NewGuid();
        var r1 = await RuleAsync(_dqa, groupOne);
        var r2 = await RuleAsync(_lab, Guid.NewGuid());

        await _expander.ExpandAsync(r1);
        await _expander.ExpandAsync(r2);

        (await DepartmentAssignmentsOfAsync(_x)).ShouldBeEmpty();
        (await DepartmentAssignmentsOfAsync(_y)).ShouldHaveSingleItem().AttendanceGroupId.ShouldBe(groupOne);
        var conflict = (await _expander.PlanAsync(r1)).Conflicts.ShouldHaveSingleItem();
        conflict.EmployeeId.ShouldBe(_x);
        conflict.RuleIds.ShouldBe(new[] { r1.Id, r2.Id }, ignoreOrder: true);
    }

    [Fact]
    public async Task Ranking_One_Branch_Above_The_Other_Hands_The_Shared_Employee_To_It()
    {
        await GivenTreeAsync();
        var groupTwo = await GroupAsync("MD-G2");
        var r1 = await RuleAsync(_dqa, await GroupAsync("MD-G1"));
        var r2 = await RuleAsync(_lab, groupTwo);
        await _expander.ExpandAsync(r1);
        await _expander.ExpandAsync(r2);

        var preview = await _ruleAppService.PreviewPrioritiseAboveAsync(r2.Id, new PrioritiseRuleDto { BelowRuleId = r1.Id });
        preview.Conflicts.ShouldBeEmpty();
        preview.Changes.ShouldContain(c => c.EmployeeId == _x && c.Kind == PlannedChangeKind.Create && c.ToGroupId == groupTwo);

        r2.PrioritiseAbove(r1);
        await _ruleRepo.UpdateAsync(r2, autoSave: true);
        var plan = await _expander.PlanAsync(r2);
        await _expander.ApplyAsync(plan);
        var below = await _expander.PlanAsync(r1);
        await _expander.ApplyAsync(below);

        plan.Conflicts.ShouldBeEmpty();
        below.Conflicts.ShouldBeEmpty();
        (await DepartmentAssignmentsOfAsync(_x)).ShouldHaveSingleItem().AttendanceGroupId.ShouldBe(groupTwo);
    }

    [Fact]
    public async Task On_One_Line_The_Child_Rule_Still_Wins_For_A_Multi_Department_Member()
    {
        await GivenTreeAsync();
        var childGroup = Guid.NewGuid();
        var parent = await RuleAsync(_center, Guid.NewGuid(), includeSub: true);
        var child = await RuleAsync(_dqa, childGroup);

        await _expander.ExpandAsync(parent);
        await _expander.ExpandAsync(child);
        await _expander.ExpandAsync(parent);

        (await DepartmentAssignmentsOfAsync(_y)).Where(a => a.ExpiryDate == null).ShouldHaveSingleItem().AttendanceGroupId.ShouldBe(childGroup);
        (await _expander.PlanAsync(parent)).Conflicts.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_Manual_Assignment_Does_Not_Hide_The_Conflict_And_Is_Left_Alone()
    {
        await GivenTreeAsync();
        var manualGroup = await GroupAsync("MD-M");
        await _assignmentRepo.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, _x, manualGroup, RuleStart, null, AssignmentSource.Manual, null), autoSave: true);
        var r1 = await RuleAsync(_dqa, Guid.NewGuid());
        var r2 = await RuleAsync(_lab, Guid.NewGuid());

        await _expander.ExpandAsync(r1);
        var plan = await _expander.PlanAsync(r2);
        await _expander.ApplyAsync(plan);

        plan.Conflicts.ShouldContain(c => c.EmployeeId == _x);
        var assignments = await _assignmentRepo.GetListByEmployeeAsync(_x);
        assignments.ShouldHaveSingleItem().Source.ShouldBe(AssignmentSource.Manual);
        var groups = new Dictionary<Guid, AttendanceGroup> { [manualGroup] = await _groupRepo.GetAsync(manualGroup) };
        ScheduleGenerator.ResolveGroup(new DateOnly(2026, 8, 3), assignments, null, groups)!.Value.Source.ShouldBe(AssignmentSource.Manual);
    }

    [Fact]
    public async Task Setup_Inspection_Reports_The_Department_Rule_Conflict_Per_Employee()
    {
        await GivenTreeAsync();
        var r1 = await RuleAsync(_dqa, await GroupAsync("MD-G1"));
        var r2 = await RuleAsync(_lab, await GroupAsync("MD-G2"));

        var period = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        var scan = await _setupIssues.FindAsync(period, SetupIssueType.RuleConflict, new[] { _x, _y });

        var issue = scan.Items.ShouldHaveSingleItem();
        issue.EmployeeId.ShouldBe(_x);
        issue.ConflictingRules.Select(r => r.RuleId).ShouldBe(new[] { r1.Id, r2.Id }, ignoreOrder: true);
        issue.ConflictingRules.ShouldAllBe(r => r.Priority == 0);
        issue.ConflictingRules.Single(r => r.RuleId == r1.Id).ShouldSatisfyAllConditions(
            r => r.TargetName.ShouldBe("研发中心/DQA部"),
            r => r.AttendanceGroupName.ShouldBe("MD-G1"),
            r => r.AttendanceGroupId.ShouldBe(r1.AttendanceGroupId));
    }

    private static readonly AttendancePeriod August = new(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));

    private Task HoldAsync(Guid employeeId, AssignmentSource source, DateOnly from, DateOnly? to = null)
        => _assignmentRepo.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, employeeId, Guid.NewGuid(), from, to, source,
            source == AssignmentSource.Manual ? null : Guid.NewGuid()), autoSave: true);

    [Fact]
    public async Task Setup_Inspection_Reports_Only_The_Days_No_Higher_Assignment_Decides()
    {
        await GivenTreeAsync();
        await RuleAsync(_dqa, Guid.NewGuid());
        await RuleAsync(_lab, Guid.NewGuid());
        await HoldAsync(_x, AssignmentSource.Manual, RuleStart, new DateOnly(2026, 8, 15));

        var issue = (await _setupIssues.FindAsync(August, SetupIssueType.RuleConflict, new[] { _x })).Items.ShouldHaveSingleItem();
        issue.GapFrom.ShouldBe(new DateOnly(2026, 8, 16));
        issue.GapTo.ShouldBe(new DateOnly(2026, 8, 31));
        issue.MissingDays.ShouldBe(16);

        // 标签规则排在部门规则之上，它接手的日子也不再算部门规则冲突
        await HoldAsync(_x, AssignmentSource.TagRule, new DateOnly(2026, 8, 16));
        (await _setupIssues.FindAsync(August, SetupIssueType.RuleConflict, new[] { _x })).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_Rule_Conflict_Scenario_Lists_The_Employee_No_Department_Rule_Can_Claim_Until_A_Higher_Source_Decides()
    {
        await GivenTreeAsync();
        await RuleAsync(_dqa, Guid.NewGuid());
        await RuleAsync(_lab, Guid.NewGuid());
        var input = new GetAssignmentScenarioListInput { Scenario = AssignmentScenario.RuleConflict };

        var items = (await _assignmentAppService.GetScenarioListAsync(input)).Items;
        items.ShouldContain(i => i.EmployeeId == _x);
        items.ShouldNotContain(i => i.EmployeeId == _y);

        await HoldAsync(_x, AssignmentSource.Manual, RuleStart);
        (await _assignmentAppService.GetScenarioListAsync(input)).Items.ShouldNotContain(i => i.EmployeeId == _x);
    }

    [Fact]
    public async Task The_Excluded_Without_Manual_Scenario_Reads_The_Winning_Rule_Of_Any_Department()
    {
        // 管 X 的是挂在他第二个部门上的高档规则；它把 X 排除了，又没有手工分配顶上
        await GivenTreeAsync();
        await RuleAsync(_dqa, Guid.NewGuid());
        var winner = await RuleAsync(_lab, Guid.NewGuid(), priority: 1);
        winner.SetExcluded(new[] { _x });
        await _ruleRepo.UpdateAsync(winner, autoSave: true);

        var items = (await _assignmentAppService.GetScenarioListAsync(new GetAssignmentScenarioListInput { Scenario = AssignmentScenario.ExcludedWithoutManual })).Items;

        items.ShouldContain(i => i.EmployeeId == _x && i.RuleId == winner.Id);
    }

    private static readonly DateOnly January10 = new(2026, 1, 10);
    private static readonly DateOnly February1 = new(2026, 2, 1);
    private static readonly DateOnly March1 = new(2026, 3, 1);

    [Fact]
    public async Task A_Future_More_Specific_Rule_Takes_Over_Only_From_Its_Effective_Date()
    {
        await GivenTreeAsync();
        var parentGroup = Guid.NewGuid();
        var childGroup = Guid.NewGuid();
        var parent = await RuleAsync(_center, parentGroup, includeSub: true);
        await _expander.ExpandAsync(parent, January10);
        var child = await RuleAsync(_dqa, childGroup, effective: March1);

        await _expander.ExpandAsync(parent, February1);
        await _expander.ExpandAsync(child, February1);

        var held = (await DepartmentAssignmentsOfAsync(_y)).OrderBy(a => a.EffectiveDate).ToList();
        held.Count.ShouldBe(2);
        held[0].ShouldSatisfyAllConditions(
            a => a.RuleId.ShouldBe(parent.Id), a => a.EffectiveDate.ShouldBe(January10), a => a.ExpiryDate.ShouldBe(new DateOnly(2026, 2, 28)));
        held[1].ShouldSatisfyAllConditions(
            a => a.RuleId.ShouldBe(child.Id), a => a.EffectiveDate.ShouldBe(March1), a => a.ExpiryDate.ShouldBeNull());
        (await _expander.PlanAsync(parent, February1)).Changes.ShouldBeEmpty();
        (await _expander.PlanAsync(child, February1)).Changes.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_Future_Cross_Branch_Conflict_Still_Assigns_Until_The_Day_Before_It_Starts()
    {
        await GivenTreeAsync();
        var r1 = await RuleAsync(_dqa, Guid.NewGuid());
        var r2 = await RuleAsync(_lab, Guid.NewGuid(), effective: March1);

        await _expander.ExpandAsync(r1, February1);
        await _expander.ExpandAsync(r2, February1);

        var held = (await DepartmentAssignmentsOfAsync(_x)).ShouldHaveSingleItem();
        held.RuleId.ShouldBe(r1.Id);
        held.EffectiveDate.ShouldBe(February1);
        held.ExpiryDate.ShouldBe(new DateOnly(2026, 2, 28));
        (await DepartmentAssignmentsOfAsync(_y)).ShouldHaveSingleItem().ExpiryDate.ShouldBeNull();
        (await _expander.PlanAsync(r1, February1)).Conflicts.ShouldContain(c => c.EmployeeId == _x);
    }

    [Fact]
    public async Task An_Assignment_Held_Before_A_Conflict_Appears_Is_Kept_And_The_Conflict_Reported()
    {
        await GivenTreeAsync();
        var r1 = await RuleAsync(_dqa, Guid.NewGuid());
        await _expander.ExpandAsync(r1, January10);
        var r2 = await RuleAsync(_lab, Guid.NewGuid());

        var plan = await _expander.PlanAsync(r2, February1);
        await _expander.ApplyAsync(plan);
        await _expander.ExpandAsync(r1, February1);

        plan.Conflicts.ShouldContain(c => c.EmployeeId == _x);
        var held = (await DepartmentAssignmentsOfAsync(_x)).ShouldHaveSingleItem();
        held.RuleId.ShouldBe(r1.Id);
        held.ExpiryDate.ShouldBeNull();
    }
}

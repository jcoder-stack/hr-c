using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using Shouldly;
using Volo.Abp.Guids;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class AssignmentRuleExpander_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly AssignmentRuleExpander _expander;
    private readonly IAssignmentRuleRepository _ruleRepo;
    private readonly IEmployeeAssignmentRepository _assignmentRepo;
    private readonly IEmployeeRepository _employeeRepo;
    private readonly IGuidGenerator _guidGenerator;

    public AssignmentRuleExpander_Tests()
    {
        _expander = GetRequiredService<AssignmentRuleExpander>();
        _ruleRepo = GetRequiredService<IAssignmentRuleRepository>();
        _assignmentRepo = GetRequiredService<IEmployeeAssignmentRepository>();
        _employeeRepo = GetRequiredService<IEmployeeRepository>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    [Fact]
    public async Task Should_Plan_And_Then_Apply_A_Department_Rule_Including_Sub_Departments()
    {
        var groupId = Guid.NewGuid();
        var rule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, groupId, AttendanceTestData.DepartmentRootId, includeSubDepartments: true, new DateOnly(2026, 1, 1), null, priority: 0);
        await _ruleRepo.InsertAsync(rule, autoSave: true);

        var plan = await _expander.PlanAsync(rule);

        plan.Created.ShouldBe(2);   // 张三(平台组=子部门) + 李四(研发中心)
        plan.Changes.ShouldAllBe(c => c.Reason == ChangeReason.Joined);
        (await _assignmentRepo.GetListByRuleAsync(rule.Id)).ShouldBeEmpty();

        var outcome = await _expander.ApplyAsync(plan);

        outcome.Created.ShouldBe(plan.Created);
        outcome.Changes.ShouldBe(plan.Changes);
        outcome.AffectedEmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId }, ignoreOrder: true);
        var rows = await _assignmentRepo.GetListByRuleAsync(rule.Id);
        rows.Count.ShouldBe(2);
        rows.ShouldAllBe(a => a.Source == AssignmentSource.DepartmentRule && a.RuleId == rule.Id && a.AttendanceGroupId == groupId);
    }

    [Fact]
    public async Task Should_Not_Duplicate_On_Second_Expand_And_Close_When_Employee_Leaves_Department()
    {
        var rule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, Guid.NewGuid(), AttendanceTestData.DepartmentChildId, false, new DateOnly(2026, 1, 1), null, priority: 0);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        (await _expander.ExpandAsync(rule)).Created.ShouldBe(1);
        ShouldBeNoChange(await _expander.ExpandAsync(rule));

        // 部门变更要在同一个工作单元里读—改—存：拆成两个隐式工作单元会让员工对象脱管，
        // Departments 集合的 Clear() 不会随 UpdateAsync 生成对旧行的删除，留下一条不该在的部门归属
        await WithUnitOfWorkAsync(async () =>
        {
            var zhang = await _employeeRepo.GetAsync(AttendanceTestData.EmployeeAId);
            zhang.SetDepartment(AttendanceTestData.DepartmentRootId, "研发中心", Guid.NewGuid);
            await _employeeRepo.UpdateAsync(zhang, autoSave: true);
        });

        (await _expander.ExpandAsync(rule, asOf: new DateOnly(2026, 7, 1))).Closed.ShouldBe(1);
        var remaining = await _assignmentRepo.GetListByRuleAsync(rule.Id);
        remaining.Single().ExpiryDate.ShouldBe(new DateOnly(2026, 6, 30));
    }

    [Fact]
    public async Task Should_Backfill_A_New_Hire_To_The_Hire_Date_But_Not_An_Employee_Who_Already_Has_Assignments()
    {
        var zhang = await _employeeRepo.GetAsync(AttendanceTestData.EmployeeAId);
        zhang.CorrectHireDate(new DateOnly(2026, 1, 5));
        await _employeeRepo.UpdateAsync(zhang, autoSave: true);
        var li = await _employeeRepo.GetAsync(AttendanceTestData.EmployeeBId);
        li.CorrectHireDate(new DateOnly(2026, 1, 5));
        await _employeeRepo.UpdateAsync(li, autoSave: true);
        await _assignmentRepo.InsertAsync(new EmployeeAssignment(_guidGenerator.Create(), null, li.Id, Guid.NewGuid(), new DateOnly(2026, 1, 10), new DateOnly(2026, 1, 12), AssignmentSource.Manual, null), autoSave: true);

        var rule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, Guid.NewGuid(), AttendanceTestData.DepartmentRootId, includeSubDepartments: true, new DateOnly(2026, 1, 1), null, priority: 0);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        await _expander.ExpandAsync(rule);

        var rows = await _assignmentRepo.GetListByRuleAsync(rule.Id);
        rows.Single(a => a.EmployeeId == zhang.Id).EffectiveDate.ShouldBe(new DateOnly(2026, 1, 5));
        rows.Single(a => a.EmployeeId == li.Id).EffectiveDate.ShouldBe(new DateOnly(2026, 1, 15));
    }

    [Fact]
    public async Task Should_Reconcile_Only_The_Rules_An_Employee_Is_Covered_By()
    {
        // 张三在平台组：祖先部门研发中心上的「含子部门」规则命中，同一部门上不含子部门的规则不命中
        var ancestorGroupId = Guid.NewGuid();
        var ancestorRule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, ancestorGroupId, AttendanceTestData.DepartmentRootId, includeSubDepartments: true, new DateOnly(2026, 1, 1), null, priority: 0);
        var unrelatedRule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, Guid.NewGuid(), AttendanceTestData.DepartmentRootId, includeSubDepartments: false, new DateOnly(2026, 1, 1), null, priority: 0);
        await _ruleRepo.InsertAsync(ancestorRule, autoSave: true);
        await _ruleRepo.InsertAsync(unrelatedRule, autoSave: true);

        await _expander.ExpandForEmployeesAsync(new[] { AttendanceTestData.EmployeeAId });

        (await _assignmentRepo.GetListByRuleAsync(unrelatedRule.Id)).ShouldBeEmpty();
        (await _assignmentRepo.GetListByEmployeeAsync(AttendanceTestData.EmployeeAId))
            .ShouldHaveSingleItem().AttendanceGroupId.ShouldBe(ancestorGroupId);
    }

    [Fact]
    public async Task Should_Hand_A_Moved_Employee_Over_From_The_Old_Rule_To_The_One_Covering_The_New_Department()
    {
        var childGroup = Guid.NewGuid(); var rootGroup = Guid.NewGuid();
        var childRule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, childGroup, AttendanceTestData.DepartmentChildId, includeSubDepartments: false, new DateOnly(2026, 1, 1), null, priority: 0);
        var rootRule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, rootGroup, AttendanceTestData.DepartmentRootId, includeSubDepartments: true, new DateOnly(2026, 1, 1), null, priority: 0);
        await _ruleRepo.InsertAsync(childRule, autoSave: true);
        await _ruleRepo.InsertAsync(rootRule, autoSave: true);
        await _expander.ExpandAsync(childRule);
        await _expander.ExpandAsync(rootRule);

        await MoveToRootAsync();
        await _expander.ExpandForEmployeesAsync(new[] { AttendanceTestData.EmployeeAId }, asOf: new DateOnly(2026, 3, 1));

        var rows = (await _assignmentRepo.GetListByEmployeeAsync(AttendanceTestData.EmployeeAId)).OrderBy(a => a.EffectiveDate).ToList();
        rows.Count.ShouldBe(2);
        rows[0].AttendanceGroupId.ShouldBe(childGroup);
        rows[0].ExpiryDate.ShouldBe(new DateOnly(2026, 2, 28));
        rows[1].AttendanceGroupId.ShouldBe(rootGroup);
        rows[1].EffectiveDate.ShouldBe(new DateOnly(2026, 3, 1));
    }

    // 同一个工作单元里读—改—存，理由见上面 Should_Not_Duplicate_On_Second_Expand_And_Close_When_Employee_Leaves_Department 的注释
    private Task MoveToRootAsync() => WithUnitOfWorkAsync(async () =>
    {
        var zhang = await _employeeRepo.GetAsync(AttendanceTestData.EmployeeAId);
        zhang.SetDepartment(AttendanceTestData.DepartmentRootId, "研发中心", Guid.NewGuid);
        await _employeeRepo.UpdateAsync(zhang, autoSave: true);
    });

    private static void ShouldBeNoChange(ExpansionOutcome outcome)
    {
        outcome.Created.ShouldBe(0);
        outcome.Updated.ShouldBe(0);
        outcome.Closed.ShouldBe(0);
        outcome.AffectedEmployeeIds.ShouldBeEmpty();
    }
}

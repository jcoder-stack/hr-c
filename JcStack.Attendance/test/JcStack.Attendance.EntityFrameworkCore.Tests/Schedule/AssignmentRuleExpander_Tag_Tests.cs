using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Settlement;
using Shouldly;
using Volo.Abp.Guids;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class AssignmentRuleExpander_Tag_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly AssignmentRuleExpander _expander;
    private readonly IAssignmentRuleRepository _ruleRepo;
    private readonly IEmployeeAssignmentRepository _assignmentRepo;
    private readonly IEmployeeTagRepository _tagRepo;
    private readonly IEmployeeTagMemberRepository _memberRepo;
    private readonly IGuidGenerator _guidGenerator;

    private static readonly DateOnly RuleStart = new(2026, 1, 1);

    public AssignmentRuleExpander_Tag_Tests()
    {
        _expander = GetRequiredService<AssignmentRuleExpander>();
        _ruleRepo = GetRequiredService<IAssignmentRuleRepository>();
        _assignmentRepo = GetRequiredService<IEmployeeAssignmentRepository>();
        _tagRepo = GetRequiredService<IEmployeeTagRepository>();
        _memberRepo = GetRequiredService<IEmployeeTagMemberRepository>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    [Fact]
    public async Task Should_Cover_Named_Employees_And_Department_Members_Without_Duplicating()
    {
        // 张三既被部门成员行（平台组）覆盖，又被直接点名：应当只算一个人
        var tag = await TagAsync("夜班工",
            Named(AttendanceTestData.EmployeeAId),
            Department(AttendanceTestData.DepartmentChildId, includeSub: false));
        var rule = await TagRuleAsync(tag, Guid.NewGuid());

        var outcome = await _expander.ExpandAsync(rule);

        outcome.Created.ShouldBe(1);
        outcome.AffectedEmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId });
        (await _assignmentRepo.GetListByRuleAsync(rule.Id)).ShouldAllBe(a => a.Source == AssignmentSource.TagRule && a.RuleId == rule.Id);
    }

    [Fact]
    public async Task Department_Members_Cover_The_Subtree_Only_When_Asked_And_Exclusions_Are_Skipped()
    {
        // 三条规则指向同一个组，彼此不算冲突，只看各自覆盖到谁
        var groupId = Guid.NewGuid();
        var withSub = await TagRuleAsync(await TagAsync("含子部门", Department(AttendanceTestData.DepartmentRootId, includeSub: true)), groupId);
        var withoutSub = await TagRuleAsync(await TagAsync("不含子部门", Department(AttendanceTestData.DepartmentRootId, includeSub: false)), groupId);
        var excluding = await TagRuleAsync(await TagAsync("全员", Department(AttendanceTestData.DepartmentRootId, includeSub: true)), groupId);
        excluding.SetExcluded(new[] { AttendanceTestData.EmployeeAId });
        await _ruleRepo.UpdateAsync(excluding, autoSave: true);

        (await _expander.PlanAsync(withSub)).AffectedEmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId }, ignoreOrder: true);
        (await _expander.PlanAsync(withoutSub)).AffectedEmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeBId });
        (await _expander.PlanAsync(excluding)).AffectedEmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeBId });
    }

    [Fact]
    public async Task Should_Report_A_Shared_Employee_Instead_Of_Picking_A_Tag_For_Them()
    {
        var first = await TagRuleAsync(await TagAsync("甲", Named(AttendanceTestData.EmployeeAId)), Guid.NewGuid());
        await _expander.ExpandAsync(first);
        var second = await TagRuleAsync(await TagAsync("乙", Named(AttendanceTestData.EmployeeAId), Named(AttendanceTestData.EmployeeBId)), Guid.NewGuid());

        var plan = await _expander.PlanAsync(second);

        var conflict = plan.Conflicts.ShouldHaveSingleItem();
        conflict.EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        conflict.RuleIds.ShouldBe(new[] { second.Id, first.Id }, ignoreOrder: true);

        // 冲突的人跳过，不冲突的照常建；张三在第一条规则名下的分配没有被翻动
        await _expander.ApplyAsync(plan);
        (await _assignmentRepo.GetListByRuleAsync(second.Id)).Select(a => a.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeBId });
        (await _assignmentRepo.GetListByRuleAsync(first.Id)).Single().EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
    }

    [Fact]
    public async Task Should_Not_Call_It_A_Conflict_When_Both_Tags_Point_At_The_Same_Group()
    {
        var groupId = Guid.NewGuid();
        await _expander.ExpandAsync(await TagRuleAsync(await TagAsync("甲", Named(AttendanceTestData.EmployeeAId)), groupId));
        var second = await TagRuleAsync(await TagAsync("乙", Named(AttendanceTestData.EmployeeAId)), groupId);

        (await _expander.PlanAsync(second)).Conflicts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Should_Leave_A_Department_Rule_Assignment_In_Place_When_A_Tag_Rule_Also_Covers_The_Employee()
    {
        var departmentRule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, Guid.NewGuid(), AttendanceTestData.DepartmentChildId, false, RuleStart, null, priority: 0);
        await _ruleRepo.InsertAsync(departmentRule, autoSave: true);
        await _expander.ExpandAsync(departmentRule);

        var tagRule = await TagRuleAsync(await TagAsync("夜班工", Named(AttendanceTestData.EmployeeAId)), Guid.NewGuid());
        await _expander.ExpandAsync(tagRule);

        // 两条分配并存，优先级在 ResolveGroup 里择一；撤掉标签规则时部门规则那条还在
        (await _assignmentRepo.GetListByRuleAsync(departmentRule.Id)).ShouldHaveSingleItem();
        (await _assignmentRepo.GetListByRuleAsync(tagRule.Id)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Should_Reconcile_A_Tag_Rule_After_A_Member_Is_Added()
    {
        var tag = await TagAsync("夜班工", Named(AttendanceTestData.EmployeeAId));
        var rule = await TagRuleAsync(tag, Guid.NewGuid());
        (await _expander.ExpandAsync(rule)).Created.ShouldBe(1);

        await _memberRepo.InsertAsync(EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, tag.Id, AttendanceTestData.EmployeeBId), autoSave: true);

        (await _expander.ExpandForTagAsync(tag.Id)).Created.ShouldBe(1);
        (await _assignmentRepo.GetListByRuleAsync(rule.Id)).Select(a => a.EmployeeId)
            .ShouldBe(new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId }, ignoreOrder: true);
    }

    [Fact]
    public async Task Should_Stop_Being_A_Conflict_Once_One_Rule_Is_Ranked_Above_The_Other()
    {
        var nightGroup = Guid.NewGuid();
        var nightTag = await TagAsync("夜班工", Named(AttendanceTestData.EmployeeAId));
        var night = await TagRuleAsync(nightTag, nightGroup);
        var day = await TagRuleAsync(await TagAsync("一车间全员", Department(AttendanceTestData.DepartmentRootId, includeSub: true)), Guid.NewGuid());

        // 同档：张三被两条指向不同组的规则覆盖，谁也不占
        await _expander.ExpandAsync(night);
        (await _expander.PlanAsync(day)).Conflicts.Select(c => c.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeAId });

        night.PrioritiseAbove(day);
        await _ruleRepo.UpdateAsync(night, autoSave: true);

        // 分档后两条都要重新对账：高的把让位的人收回来，低的把他们放掉。只跑一条，张三会两边都不挂
        var plan = await _expander.PlanAsync(day);
        plan.Conflicts.ShouldBeEmpty();
        await _expander.ApplyAsync(plan);
        await _expander.ExpandAsync(night);

        (await _assignmentRepo.GetListByRuleAsync(day.Id)).Select(a => a.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeBId });
        var recovered = (await _assignmentRepo.GetListByRuleAsync(night.Id)).Single();
        recovered.EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        recovered.AttendanceGroupId.ShouldBe(nightGroup);
    }

    [Fact]
    public async Task Should_Route_A_New_Member_Of_The_Higher_Rule_Away_From_The_Lower_One()
    {
        // 优先级存在的理由：分档之后，新进夜班的人自动归夜班，不需要 HR 再去白班规则里逐个排除
        var nightGroup = Guid.NewGuid();
        var nightTag = await TagAsync("夜班工", Named(AttendanceTestData.EmployeeAId));
        var night = await TagRuleAsync(nightTag, nightGroup);
        var day = await TagRuleAsync(await TagAsync("一车间全员", Department(AttendanceTestData.DepartmentRootId, includeSub: true)), Guid.NewGuid());
        night.PrioritiseAbove(day);
        await _ruleRepo.UpdateAsync(night, autoSave: true);
        await _expander.ExpandAsync(night);
        await _expander.ExpandAsync(day);
        (await _assignmentRepo.GetListByRuleAsync(day.Id)).Select(a => a.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeBId });

        // 李四也转夜班：只动标签成员，不碰任何规则
        await _memberRepo.InsertAsync(EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, nightTag.Id, AttendanceTestData.EmployeeBId), autoSave: true);
        await _expander.ExpandForEmployeesAsync(new[] { AttendanceTestData.EmployeeBId });

        (await _assignmentRepo.GetListByRuleAsync(night.Id)).Select(a => a.EmployeeId)
            .ShouldBe(new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId }, ignoreOrder: true);
        (await _assignmentRepo.GetListByRuleAsync(day.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Setup_Inspection_Lists_Both_Tag_Rules_Of_A_Conflict()
    {
        var first = await TagRuleAsync(await TagAsync("甲", Named(AttendanceTestData.EmployeeAId)), Guid.NewGuid());
        var second = await TagRuleAsync(await TagAsync("乙", Named(AttendanceTestData.EmployeeAId)), Guid.NewGuid());

        var period = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        var scan = await GetRequiredService<SetupIssueFinder>().FindAsync(period, SetupIssueType.RuleConflict, new[] { AttendanceTestData.EmployeeAId });

        var issue = scan.Items.ShouldHaveSingleItem();
        issue.ConflictingRules.Select(r => (r.RuleId, r.TargetName))
            .ShouldBe(new[] { (first.Id, (string?)"甲"), (second.Id, (string?)"乙") }, ignoreOrder: true);
    }

    [Fact]
    public async Task A_Future_Higher_Priority_Tag_Rule_Takes_Over_Only_From_Its_Effective_Date()
    {
        var today = new DateOnly(2026, 2, 1);
        var takeover = new DateOnly(2026, 3, 1);
        var day = await TagRuleAsync(await TagAsync("白班", Named(AttendanceTestData.EmployeeAId)), Guid.NewGuid());
        var night = await TagRuleAsync(await TagAsync("夜班", Named(AttendanceTestData.EmployeeAId)), Guid.NewGuid(), effective: takeover);
        night.PrioritiseAbove(day);
        await _ruleRepo.UpdateAsync(night, autoSave: true);

        await _expander.ExpandAsync(night, today);
        await _expander.ExpandAsync(day, today);

        var dayHeld = (await _assignmentRepo.GetListByRuleAsync(day.Id)).ShouldHaveSingleItem();
        dayHeld.EffectiveDate.ShouldBe(today);
        dayHeld.ExpiryDate.ShouldBe(takeover.AddDays(-1));
        (await _assignmentRepo.GetListByRuleAsync(night.Id)).ShouldHaveSingleItem().EffectiveDate.ShouldBe(takeover);
    }

    private (Guid? EmployeeId, Guid? DepartmentId, bool IncludeSub) Named(Guid employeeId) => (employeeId, null, false);
    private (Guid? EmployeeId, Guid? DepartmentId, bool IncludeSub) Department(Guid departmentId, bool includeSub) => (null, departmentId, includeSub);

    private async Task<EmployeeTag> TagAsync(string name, params (Guid? EmployeeId, Guid? DepartmentId, bool IncludeSub)[] members)
    {
        var tag = new EmployeeTag(_guidGenerator.Create(), null, name);
        await _tagRepo.InsertAsync(tag, autoSave: true);
        foreach (var (employeeId, departmentId, includeSub) in members)
            await _memberRepo.InsertAsync(employeeId is { } e
                ? EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, tag.Id, e)
                : EmployeeTagMember.ForDepartment(_guidGenerator.Create(), null, tag.Id, departmentId!.Value, includeSub), autoSave: true);
        return tag;
    }

    private async Task<AssignmentRule> TagRuleAsync(EmployeeTag tag, Guid groupId, DateOnly? effective = null)
    {
        var rule = AssignmentRule.ForTag(_guidGenerator.Create(), null, groupId, tag.Id, effective ?? RuleStart, null, priority: 0);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        return rule;
    }
}

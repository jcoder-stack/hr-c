using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Shouldly;
using Volo.Abp.Guids;
using Xunit;

namespace JcStack.Attendance.Directory;

public class EmployeeTagPreview_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeTagAppService _tags;
    private readonly IEmployeeTagRepository _tagRepo;
    private readonly IEmployeeTagMemberRepository _memberRepo;
    private readonly IAssignmentRuleRepository _ruleRepo;
    private readonly IEmployeeAssignmentRepository _assignmentRepo;
    private readonly IAttendanceGroupAppService _groupAppService;
    private readonly IShiftAppService _shiftAppService;
    private readonly IGuidGenerator _guidGenerator;

    public EmployeeTagPreview_Tests()
    {
        _tags = GetRequiredService<IEmployeeTagAppService>();
        _tagRepo = GetRequiredService<IEmployeeTagRepository>();
        _memberRepo = GetRequiredService<IEmployeeTagMemberRepository>();
        _ruleRepo = GetRequiredService<IAssignmentRuleRepository>();
        _assignmentRepo = GetRequiredService<IEmployeeAssignmentRepository>();
        _groupAppService = GetRequiredService<IAttendanceGroupAppService>();
        _shiftAppService = GetRequiredService<IShiftAppService>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    private static readonly OvertimeRuleDto[] Rules =
    {
        new() { Category = DayKindCategory.Workday, Multiplier = 1.5m },
        new() { Category = DayKindCategory.RestDay, Multiplier = 2m },
        new() { Category = DayKindCategory.PublicHoliday, Multiplier = 3m }
    };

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
            OvertimeRules = Rules.ToList()
        });
        return group.Id;
    }

    private async Task<Guid> GivenARuleOnAsync(Guid tagId, Guid groupId)
    {
        var today = await GetTodayAsync();
        var rule = AssignmentRule.ForTag(_guidGenerator.Create(), null, groupId, tagId, today, null, priority: 0);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        return rule.Id;
    }

    [Fact]
    public async Task Preview_Add_Should_Report_The_Assignments_Without_Persisting_And_Cover_The_Subtree_When_Asked()
    {
        var tag = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = "夜班工", IsActive = true });
        await GivenARuleOnAsync(tag.Id, await CreateGroupAsync("TAG-RULE"));

        var plan = await _tags.PreviewAddEmployeesAsync(tag.Id,
            new AddTagEmployeesDto { EmployeeIds = new List<Guid> { AttendanceTestData.EmployeeAId } });

        plan.Changes.ShouldContain(c => c.EmployeeId == AttendanceTestData.EmployeeAId);
        plan.Created.ShouldBe(1);
        (await _memberRepo.GetListByTagAsync(tag.Id)).ShouldBeEmpty();

        var withSub = await _tags.PreviewAddDepartmentAsync(tag.Id,
            new AddTagDepartmentDto { DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = true });
        var withoutSub = await _tags.PreviewAddDepartmentAsync(tag.Id,
            new AddTagDepartmentDto { DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = false });
        withSub.Changes.Count.ShouldBeGreaterThan(withoutSub.Changes.Count);
    }

    [Fact]
    public async Task Member_Rows_Carry_The_WeCom_Account_Of_A_Named_Employee()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            var employees = GetRequiredService<IEmployeeRepository>();
            var employee = await employees.GetAsync(AttendanceTestData.EmployeeAId, includeDetails: true);
            employee.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, "zhangsan");
            await employees.UpdateAsync(employee, autoSave: true);
        });
        var tag = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = "带账号", IsActive = true });
        await _tags.AddEmployeesAsync(tag.Id, new AddTagEmployeesDto { EmployeeIds = new List<Guid> { AttendanceTestData.EmployeeAId } });

        var members = await _tags.GetMembersAsync(tag.Id);

        members.Rows.Single().WeComAccount.ShouldBe("zhangsan");
    }

    [Fact]
    public async Task Deactivating_A_Tag_With_A_Live_Rule_Is_Refused_By_Both_Preview_And_Save_While_Renaming_Changes_Nothing()
    {
        var tag = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = "会被停用", IsActive = true });
        await GivenARuleOnAsync(tag.Id, await CreateGroupAsync("TAG-RULE"));
        await _tags.AddEmployeesAsync(tag.Id, new AddTagEmployeesDto { EmployeeIds = new List<Guid> { AttendanceTestData.EmployeeAId } });

        // 改名不改成员，也就不改任何分配——预览必须说「什么都不会变」，而不是把现状当成变化报一遍
        (await _tags.PreviewUpdateAsync(tag.Id, new CreateUpdateEmployeeTagDto { Name = "新名", IsActive = true })).Changes.Count.ShouldBe(0);

        var deactivate = new CreateUpdateEmployeeTagDto { Name = "会被停用", IsActive = false };
        var previewed = await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _tags.PreviewUpdateAsync(tag.Id, deactivate));
        var saved = await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _tags.UpdateAsync(tag.Id, deactivate));

        foreach (var ex in new[] { previewed, saved })
        {
            ex.Code.ShouldBe(AttendanceErrorCodes.EmployeeTagInUse);
            ex.Data["RuleCount"].ShouldBe(1);
        }
        (await _tagRepo.GetAsync(tag.Id)).IsActive.ShouldBeTrue();

        // 规则都已失效的标签可以停用
        var today = await GetTodayAsync();
        var expired = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = "旧标签", IsActive = true });
        await _ruleRepo.InsertAsync(AssignmentRule.ForTag(_guidGenerator.Create(), null, await CreateGroupAsync("TAG-OLD"), expired.Id,
            today.AddDays(-30), today.AddDays(-1), priority: 0), autoSave: true);
        (await _tags.UpdateAsync(expired.Id, new CreateUpdateEmployeeTagDto { Name = "旧标签", IsActive = false })).IsActive.ShouldBeFalse();
    }

    [Fact]
    public async Task Preview_Should_Reject_What_The_Save_Would_Reject()
    {
        // 企微来的标签整条只读，加人一定会被拒；预览若照常出计划，HR 会拿到一份写入必然 400 的答案
        var readOnly = new EmployeeTag(_guidGenerator.Create(), null, "企微标签", TagSource.WeCom, 1, null);
        await _tagRepo.InsertAsync(readOnly, autoSave: true);
        await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _tags.PreviewAddEmployeesAsync(readOnly.Id,
            new AddTagEmployeesDto { EmployeeIds = new List<Guid> { AttendanceTestData.EmployeeAId } }));

        // 真实端点没有「改子树开关」这个动作：同一个部门再加一次是重复成员，直接拒绝
        var tag = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = "已含整部门", IsActive = true });
        await _tags.AddDepartmentAsync(tag.Id,
            new AddTagDepartmentDto { DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = false });
        await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _tags.PreviewAddDepartmentAsync(tag.Id,
            new AddTagDepartmentDto { DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = true }));
    }

    private async Task<(Guid TagId, Guid RuleId, List<Guid> MemberIds)> GivenATagWithTwoNamedMembersAsync(string name, string groupCode)
    {
        var tag = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = name, IsActive = true });
        var ruleId = await GivenARuleOnAsync(tag.Id, await CreateGroupAsync(groupCode));
        await _tags.AddEmployeesAsync(tag.Id, new AddTagEmployeesDto
        {
            EmployeeIds = new List<Guid> { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId }
        });
        var memberIds = (await _memberRepo.GetListByTagAsync(tag.Id)).Select(m => m.Id).ToList();
        return (tag.Id, ruleId, memberIds);
    }

    [Fact]
    public async Task Remove_Several_Members_Should_Preview_What_Happens_And_Then_Do_Exactly_That()
    {
        var scene = await GivenATagWithTwoNamedMembersAsync("一起移出", "TAG-BATCH");
        var input = new RemoveTagMembersDto { MemberIds = scene.MemberIds };

        var plan = await _tags.PreviewRemoveMembersAsync(scene.TagId, input);

        plan.Changes.Select(c => c.EmployeeId).ShouldBe(
            new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId }, ignoreOrder: true);
        (await _memberRepo.GetListByTagAsync(scene.TagId)).Count.ShouldBe(2);

        var after = await _tags.RemoveMembersAsync(scene.TagId, input);

        after.Rows.ShouldBeEmpty();
        (await _memberRepo.GetListByTagAsync(scene.TagId)).ShouldBeEmpty();
        var today = await GetTodayAsync();
        (await _assignmentRepo.GetListByRuleAsync(scene.RuleId)).Where(a => a.Overlaps(today, null)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Removing_Members_Should_Reject_The_Whole_Request_When_One_Belongs_To_Another_Tag()
    {
        var scene = await GivenATagWithTwoNamedMembersAsync("整批拒绝", "TAG-BATCH2");
        var other = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = "别的标签", IsActive = true });
        await _tags.AddEmployeesAsync(other.Id, new AddTagEmployeesDto { EmployeeIds = new List<Guid> { AttendanceTestData.EmployeeAId } });
        var foreign = (await _memberRepo.GetListByTagAsync(other.Id)).Single().Id;
        var input = new RemoveTagMembersDto { MemberIds = new List<Guid> { scene.MemberIds[0], foreign } };

        await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(() => _tags.PreviewRemoveMemberAsync(scene.TagId, foreign));
        await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(() => _tags.PreviewRemoveMembersAsync(scene.TagId, input));
        await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(() => _tags.RemoveMembersAsync(scene.TagId, input));

        (await _memberRepo.GetListByTagAsync(scene.TagId)).Count.ShouldBe(2);
    }
}

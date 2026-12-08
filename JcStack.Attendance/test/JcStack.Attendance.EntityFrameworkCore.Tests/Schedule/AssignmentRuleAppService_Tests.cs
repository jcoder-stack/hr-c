using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Guids;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class AssignmentRuleAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IAssignmentRuleAppService _service;
    private readonly IAssignmentRuleRepository _ruleRepository;
    private readonly IEmployeeAssignmentRepository _assignmentRepository;
    private readonly IAttendanceGroupAppService _groupAppService;
    private readonly IAttendanceGroupRepository _groupRepository;
    private readonly IShiftAppService _shiftAppService;
    private readonly IGuidGenerator _guidGenerator;

    public AssignmentRuleAppService_Tests()
    {
        _service = GetRequiredService<IAssignmentRuleAppService>();
        _ruleRepository = GetRequiredService<IAssignmentRuleRepository>();
        _assignmentRepository = GetRequiredService<IEmployeeAssignmentRepository>();
        _groupAppService = GetRequiredService<IAttendanceGroupAppService>();
        _groupRepository = GetRequiredService<IAttendanceGroupRepository>();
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

    private async Task<(Guid RuleId, Guid InactiveGroupId)> SeedRuleAndInactiveGroupAsync()
    {
        var activeGroupId = await CreateGroupAsync("RULE-ACTIVE1");
        var today = await GetTodayAsync();
        var rule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, activeGroupId, AttendanceTestData.DepartmentRootId, false, today, null, priority: 0);
        await _ruleRepository.InsertAsync(rule, autoSave: true);

        var inactiveGroupId = await CreateGroupAsync("RULE-INACT2");
        await _groupAppService.DeactivateAsync(inactiveGroupId);
        return (rule.Id, inactiveGroupId);
    }

    [Fact]
    public async Task Rules_Cannot_Be_Created_Retargeted_Or_Extended_Onto_An_Inactive_Group()
    {
        // 规则展开时直接经仓储写分配，不经过分配服务的守卫；不在规则入口拦，停用组会从这条路重新长出分配
        var (ruleId, inactiveGroupId) = await SeedRuleAndInactiveGroupAsync();
        var today = await GetTodayAsync();
        var rule = await _ruleRepository.GetAsync(ruleId);

        (await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(new CreateUpdateAssignmentRuleDto
        {
            DepartmentId = AttendanceTestData.DepartmentRootId, AttendanceGroupId = inactiveGroupId, EffectiveDate = today,
        }))).Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupInactive);
        (await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(ruleId, new CreateUpdateAssignmentRuleDto
        {
            DepartmentId = rule.DepartmentId, AttendanceGroupId = inactiveGroupId, EffectiveDate = rule.EffectiveDate,
        }))).Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupInactive);

        var (expiredRuleId, expiredGroupId) = await SeedRuleOnInactiveGroupAsync("RULE-INACT3", today.AddDays(-30), today.AddDays(-1));
        (await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(expiredRuleId, new CreateUpdateAssignmentRuleDto
        {
            DepartmentId = AttendanceTestData.DepartmentRootId, AttendanceGroupId = expiredGroupId, EffectiveDate = today.AddDays(-30), ExpiryDate = null,
        }))).Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupInactive);
    }

    [Fact]
    public async Task Update_Still_Allows_Redating_A_Live_Rule_That_Already_Sits_On_An_Inactive_Group()
    {
        // 原地修一条本来就指向停用组的在用规则是在修数据，不该被拦
        var today = await GetTodayAsync();
        var (ruleId, groupId) = await SeedRuleOnInactiveGroupAsync("RULE-INACT4", today.AddDays(-30), null);
        var rule = await _ruleRepository.GetAsync(ruleId);

        var updated = await _service.UpdateAsync(ruleId, new CreateUpdateAssignmentRuleDto
        {
            DepartmentId = rule.DepartmentId, AttendanceGroupId = groupId, EffectiveDate = today.AddDays(-10), ExpiryDate = today.AddDays(10),
        });

        updated.EffectiveDate.ShouldBe(today.AddDays(-10));
        updated.ExpiryDate.ShouldBe(today.AddDays(10));
    }

    private async Task<(Guid RuleId, Guid GroupId)> SeedRuleOnInactiveGroupAsync(string code, DateOnly effective, DateOnly? expiry)
    {
        var groupId = await CreateGroupAsync(code);
        var rule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, groupId, AttendanceTestData.DepartmentRootId, false, effective, expiry, priority: 0);
        await _ruleRepository.InsertAsync(rule, autoSave: true);
        // 组上还挂着规则时 DeactivateAsync 会拒绝，这里要的正是「组已停用而规则仍在」这一现场
        var group = await _groupRepository.GetAsync(groupId);
        await _groupRepository.UpdateAsync(group.SetActive(false), autoSave: true);
        return (rule.Id, groupId);
    }

    private async Task<(Guid RuleId, Guid TagId, Guid GroupId)> SeedRuleOnInactiveTagAsync(DateOnly effective, DateOnly? expiry)
    {
        var groupId = await CreateGroupAsync("RULE-TAG");
        var tag = await GetRequiredService<Directory.IEmployeeTagAppService>().CreateAsync(new Directory.CreateUpdateEmployeeTagDto { Name = "已停用", IsActive = false });
        // 标签上还挂着在用规则时手工停用会被拒绝，这里要的正是「标签已停用而规则仍在」这一现场
        var rule = AssignmentRule.ForTag(_guidGenerator.Create(), null, groupId, tag.Id, effective, expiry, priority: 0);
        await _ruleRepository.InsertAsync(rule, autoSave: true);
        return (rule.Id, tag.Id, groupId);
    }

    [Fact]
    public async Task Create_Preview_And_Retarget_Are_Refused_When_The_Rule_Targets_An_Inactive_Tag()
    {
        // 成员解析不看标签停没停用，规则一建就会照常给人出分配，而标签在列表里已经看不见了
        var today = await GetTodayAsync();
        var (_, inactiveTagId, groupId) = await SeedRuleOnInactiveTagAsync(today, null);
        var (ruleId, _) = await SeedRuleAndInactiveGroupAsync();
        var rule = await _ruleRepository.GetAsync(ruleId);

        var created = await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(new CreateUpdateAssignmentRuleDto
        {
            TagId = inactiveTagId, AttendanceGroupId = groupId, EffectiveDate = today,
        }));
        var previewed = await Should.ThrowAsync<BusinessException>(() => _service.PreviewSaveAsync(new PreviewAssignmentRuleDto
        {
            TagId = inactiveTagId, AttendanceGroupId = groupId, EffectiveDate = today,
        }));
        var retargeted = await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(ruleId, new CreateUpdateAssignmentRuleDto
        {
            TagId = inactiveTagId, AttendanceGroupId = rule.AttendanceGroupId, EffectiveDate = rule.EffectiveDate,
        }));

        foreach (var ex in new[] { created, previewed, retargeted })
            ex.Code.ShouldBe(AttendanceErrorCodes.EmployeeTagInactive);
    }

    [Fact]
    public async Task A_Live_Rule_On_An_Inactive_Tag_Can_Be_Ended_But_Not_Extended_Again()
    {
        // 停用标签之前留下的在用规则，HR 要能把它改到期，才谈得上收拾
        var today = await GetTodayAsync();
        var (ruleId, tagId, groupId) = await SeedRuleOnInactiveTagAsync(today.AddDays(-30), null);

        var updated = await _service.UpdateAsync(ruleId, new CreateUpdateAssignmentRuleDto
        {
            TagId = tagId, AttendanceGroupId = groupId, EffectiveDate = today.AddDays(-30), ExpiryDate = today.AddDays(-1),
        });
        updated.ExpiryDate.ShouldBe(today.AddDays(-1));

        var ex = await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(ruleId, new CreateUpdateAssignmentRuleDto
        {
            TagId = tagId, AttendanceGroupId = groupId, EffectiveDate = today.AddDays(-30), ExpiryDate = null,
        }));
        ex.Code.ShouldBe(AttendanceErrorCodes.EmployeeTagInactive);
    }

    [Fact]
    public async Task Saving_A_Rule_Reconciles_Its_Assignments_And_Regenerates_Every_Affected_Day()
    {
        var firstGroupId = await CreateGroupAsync("RULE-RECON1");
        var secondGroupId = await CreateGroupAsync("RULE-RECON2");
        var today = await GetTodayAsync();
        var originalExpiry = today.AddDays(60);   // 落在排班地平线内，否则上界会被地平线截断，测不出新旧区间的并集
        CreateUpdateAssignmentRuleDto Input(Guid groupId, DateOnly expiry) => new()
        {
            DepartmentId = AttendanceTestData.DepartmentChildId, AttendanceGroupId = groupId, EffectiveDate = today, ExpiryDate = expiry
        };

        AssignmentRuleDto rule;
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            rule = await _service.CreateAsync(Input(firstGroupId, originalExpiry));
            rule.LastExpansion.ShouldNotBeNull().Created.ShouldBe(1);
            var assignment = (await _assignmentRepository.GetListByEmployeeAsync(AttendanceTestData.EmployeeAId)).ShouldHaveSingleItem();
            assignment.AttendanceGroupId.ShouldBe(firstGroupId);
            assignment.RuleId.ShouldBe(rule.Id);
            var args = capture.Captured.ShouldHaveSingleItem().ShouldBeOfType<RegenerateScheduleArgs>();
            args.EmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId });
            args.From.ShouldBe(today);
        }

        var moved = await _service.UpdateAsync(rule.Id, Input(secondGroupId, originalExpiry));
        moved.LastExpansion.ShouldNotBeNull().Created.ShouldBe(1);
        (await _assignmentRepository.GetListByEmployeeAsync(AttendanceTestData.EmployeeAId)).ShouldHaveSingleItem().AttendanceGroupId.ShouldBe(secondGroupId);

        // 缩短失效日后，让出来的那段日子要按剩余配置重排，只按新区间入队会把它留在旧排班上
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            await _service.UpdateAsync(rule.Id, Input(secondGroupId, today.AddDays(30)));
            capture.Captured.ShouldHaveSingleItem().ShouldBeOfType<RegenerateScheduleArgs>().To.ShouldBeGreaterThanOrEqualTo(originalExpiry);
        }
    }

    [Fact]
    public async Task Explicit_Expansion_Requests_A_Regeneration_Only_When_It_Changed_Something()
    {
        var groupId = await CreateGroupAsync("RULE-RECON4");
        var today = await GetTodayAsync();
        var rule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, groupId, AttendanceTestData.DepartmentChildId, false, today, null, priority: 0);
        await _ruleRepository.InsertAsync(rule, autoSave: true);

        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            (await _service.ExpandAsync(rule.Id)).Created.ShouldBe(1);
            capture.Captured.ShouldHaveSingleItem().ShouldBeOfType<RegenerateScheduleArgs>()
                .EmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId });
        }

        // 二次展开什么都没改，没有人的排班需要重算
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            (await _service.ExpandAsync(rule.Id)).Created.ShouldBe(0);
            capture.Captured.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Previewing_A_Save_Lists_The_Changes_Without_Writing_Anything()
    {
        var firstGroupId = await CreateGroupAsync("RULE-PREVIEW1");
        var secondGroupId = await CreateGroupAsync("RULE-PREVIEW2");
        var today = await GetTodayAsync();

        var plan = await _service.PreviewSaveAsync(new PreviewAssignmentRuleDto
        {
            DepartmentId = AttendanceTestData.DepartmentChildId, AttendanceGroupId = firstGroupId, EffectiveDate = today
        });
        plan.Created.ShouldBe(1);
        var change = plan.Changes.ShouldHaveSingleItem();
        change.EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        change.Kind.ShouldBe(PlannedChangeKind.Create);
        change.ToGroupName.ShouldBe("RULE-PREVIEW1");
        change.DepartmentName.ShouldBe("研发中心/平台组");
        (await _ruleRepository.GetListAsync()).ShouldBeEmpty();
        (await _assignmentRepository.GetListByEmployeeAsync(AttendanceTestData.EmployeeAId)).ShouldBeEmpty();

        var rule = await _service.CreateAsync(new CreateUpdateAssignmentRuleDto
        {
            DepartmentId = AttendanceTestData.DepartmentChildId, AttendanceGroupId = firstGroupId, EffectiveDate = today
        });
        var retarget = await _service.PreviewSaveAsync(new PreviewAssignmentRuleDto
        {
            Id = rule.Id, DepartmentId = AttendanceTestData.DepartmentChildId, AttendanceGroupId = secondGroupId, EffectiveDate = today
        });
        retarget.Created.ShouldBe(1);
        retarget.Changes.Count(c => c.Kind == PlannedChangeKind.Delete && c.Reason == ChangeReason.GroupChanged).ShouldBe(1);
        (await _ruleRepository.GetAsync(rule.Id)).AttendanceGroupId.ShouldBe(firstGroupId);
        (await _assignmentRepository.GetListByEmployeeAsync(AttendanceTestData.EmployeeAId)).ShouldHaveSingleItem().AttendanceGroupId.ShouldBe(firstGroupId);
    }

    [Fact]
    public async Task Previewing_A_Save_Is_Refused_Exactly_Where_The_Save_Itself_Would_Be()
    {
        var today = await GetTodayAsync();
        var (ruleId, groupId) = await SeedRuleOnInactiveGroupAsync("RULE-PREVIEW3", today.AddDays(-30), null);
        var rule = await _ruleRepository.GetAsync(ruleId);

        var plan = await _service.PreviewSaveAsync(new PreviewAssignmentRuleDto
        {
            Id = ruleId, DepartmentId = rule.DepartmentId, AttendanceGroupId = groupId, EffectiveDate = rule.EffectiveDate, ExpiryDate = today.AddDays(10)
        });

        plan.RuleId.ShouldBe(ruleId);

        var otherInactiveGroupId = await CreateGroupAsync("RULE-PREVIEW4");
        await _groupAppService.DeactivateAsync(otherInactiveGroupId);
        var ex = await Should.ThrowAsync<BusinessException>(() => _service.PreviewSaveAsync(new PreviewAssignmentRuleDto
        {
            Id = ruleId, DepartmentId = rule.DepartmentId, AttendanceGroupId = otherInactiveGroupId, EffectiveDate = rule.EffectiveDate
        }));
        ex.Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupInactive);
    }

    [Fact]
    public async Task Excluding_An_Employee_Takes_His_Rule_Assignment_Away_And_Restoring_Gives_It_Back()
    {
        var groupId = await CreateGroupAsync("RULE-EXCL");
        var today = await GetTodayAsync();
        var rule = await _service.CreateAsync(new CreateUpdateAssignmentRuleDto
        {
            DepartmentId = AttendanceTestData.DepartmentChildId, AttendanceGroupId = groupId, EffectiveDate = today
        });

        var excluded = await _service.AddExclusionAsync(rule.Id, new RuleExclusionDto { EmployeeId = AttendanceTestData.EmployeeAId });

        excluded.ExcludedEmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId });
        (await _assignmentRepository.GetListByRuleAsync(rule.Id)).ShouldBeEmpty();

        var restored = await _service.RemoveExclusionAsync(rule.Id, AttendanceTestData.EmployeeAId);

        restored.ExcludedEmployeeIds.ShouldBeEmpty();
        (await _assignmentRepository.GetListByRuleAsync(rule.Id)).ShouldHaveSingleItem().AttendanceGroupId.ShouldBe(groupId);
    }

    [Fact]
    public async Task Keyword_Matches_The_Department_Of_The_Rule()
    {
        var groupId = await CreateGroupAsync("RULE-FILTER");
        var today = await GetTodayAsync();
        foreach (var departmentId in new[] { AttendanceTestData.DepartmentRootId, AttendanceTestData.DepartmentChildId })
            await _ruleRepository.InsertAsync(AssignmentRule.ForDepartment(_guidGenerator.Create(), null, groupId, departmentId, false, today, null, priority: 0), autoSave: true);

        var result = await _service.GetListAsync(new GetAssignmentRuleListInput { Filter = "平台" });

        result.Items.ShouldHaveSingleItem().DepartmentId.ShouldBe(AttendanceTestData.DepartmentChildId);
    }

    [Fact]
    public async Task Members_Splits_Into_Assigned_Excluded_And_Overridden_By_Manual()
    {
        var groupId = await CreateGroupAsync("RULE-MEMBERS");
        var manualGroupId = await CreateGroupAsync("RULE-MEMBERS-MANUAL");
        var today = await GetTodayAsync();
        var rule = await _service.CreateAsync(new CreateUpdateAssignmentRuleDto
        {
            DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = true, AttendanceGroupId = groupId,
            EffectiveDate = today, ExcludedEmployeeIds = { AttendanceTestData.EmployeeBId }
        });
        var manual = await GetRequiredService<IEmployeeAssignmentAppService>().CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = manualGroupId, EffectiveDate = today
        });

        var members = await _service.GetMembersAsync(rule.Id);

        members.Assigned.ShouldHaveSingleItem().EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        members.Excluded.ShouldHaveSingleItem().EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);
        var overridden = members.OverriddenByManual.ShouldHaveSingleItem();
        overridden.EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        overridden.WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);
        overridden.ManualAssignmentId.ShouldBe(manual.Id);
        overridden.CurrentGroupId.ShouldBe(manualGroupId);
    }

    [Fact]
    public async Task Members_Current_Group_Follows_The_Roster_Over_The_Rule()
    {
        var groupId = await CreateGroupAsync("RULE-MEMBERS-R");
        var rosterGroupId = await CreateGroupAsync("RULE-MEMBERS-ROSTER");
        var today = await GetTodayAsync();
        var rule = await _service.CreateAsync(new CreateUpdateAssignmentRuleDto
        {
            DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = true, AttendanceGroupId = groupId,
            EffectiveDate = today, ExcludedEmployeeIds = { AttendanceTestData.EmployeeBId }
        });
        await _assignmentRepository.InsertAsync(new EmployeeAssignment(_guidGenerator.Create(), null, AttendanceTestData.EmployeeAId, rosterGroupId,
            today, null, AssignmentSource.Roster, null), autoSave: true);

        var members = await _service.GetMembersAsync(rule.Id);

        members.Assigned.ShouldHaveSingleItem().CurrentGroupId.ShouldBe(rosterGroupId);
    }
}

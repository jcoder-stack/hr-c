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

/// <summary>标签变动之后，曾经让位给它的其它标签规则要跟着重新对账，否则被它接管过的人一条标签分配都不剩。</summary>
public class EmployeeTagReconcile_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeTagAppService _tags;
    private readonly IEmployeeTagMemberRepository _memberRepo;
    private readonly IAssignmentRuleRepository _ruleRepo;
    private readonly IEmployeeAssignmentRepository _assignmentRepo;
    private readonly IAttendanceGroupAppService _groupAppService;
    private readonly IShiftAppService _shiftAppService;
    private readonly IGuidGenerator _guidGenerator;

    public EmployeeTagReconcile_Tests()
    {
        _tags = GetRequiredService<IEmployeeTagAppService>();
        _memberRepo = GetRequiredService<IEmployeeTagMemberRepository>();
        _ruleRepo = GetRequiredService<IAssignmentRuleRepository>();
        _assignmentRepo = GetRequiredService<IEmployeeAssignmentRepository>();
        _groupAppService = GetRequiredService<IAttendanceGroupAppService>();
        _shiftAppService = GetRequiredService<IShiftAppService>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    [Fact]
    public async Task Removing_A_Member_From_A_Tag_Should_Preview_And_Then_Hand_Them_Back_To_The_Lower_Ranked_Tag_Rule()
    {
        var scene = await GivenARankedPairCoveringEmployeeAAsync();
        var memberId = (await _memberRepo.GetListByTagAsync(scene.HighTagId)).Single().Id;

        // 预览先说清低档规则会把人接回去，且不落库
        var plan = await _tags.PreviewRemoveMemberAsync(scene.HighTagId, memberId);
        plan.Changes.ShouldContain(c => c.EmployeeId == AttendanceTestData.EmployeeAId && c.FromGroupId == scene.HighGroupId && c.ToGroupId == null);
        plan.Changes.ShouldContain(c => c.EmployeeId == AttendanceTestData.EmployeeAId && c.Kind == PlannedChangeKind.Create && c.ToGroupId == scene.LowGroupId);
        (await LiveGroupAsync(scene.LowRuleId, AttendanceTestData.EmployeeAId)).ShouldBeNull();
        (await _memberRepo.GetListByTagAsync(scene.HighTagId)).ShouldNotBeEmpty();

        await _tags.RemoveMemberAsync(scene.HighTagId, memberId);

        (await LiveGroupAsync(scene.HighRuleId, AttendanceTestData.EmployeeAId)).ShouldBeNull();
        (await LiveGroupAsync(scene.LowRuleId, AttendanceTestData.EmployeeAId)).ShouldBe(scene.LowGroupId);
    }

    [Fact]
    public async Task Removing_A_Member_Should_Hand_Back_Someone_Whose_Assignment_Started_In_The_Past()
    {
        var today = await GetTodayAsync();
        var start = today.AddDays(-30);
        var highGroupId = await CreateGroupAsync("GA");
        var lowGroupId = await CreateGroupAsync("GB");
        var highTag = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = HighTagName, IsActive = true });
        var lowTag = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = "车间全员", IsActive = true });
        var highRuleId = await TagRuleAsync(highTag.Id, highGroupId, tagPriority: 10, effectiveDate: start);
        var lowRuleId = await TagRuleAsync(lowTag.Id, lowGroupId, tagPriority: 0, effectiveDate: start);
        // 成员行与分配直接建：走 AddEmployeesAsync 建出的分配一律从今天起算，移除时只会走「整条删掉」那一支
        var memberId = _guidGenerator.Create();
        await _memberRepo.InsertAsync(EmployeeTagMember.ForEmployee(memberId, null, highTag.Id, AttendanceTestData.EmployeeAId), autoSave: true);
        await _memberRepo.InsertAsync(EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, lowTag.Id, AttendanceTestData.EmployeeAId), autoSave: true);
        await _assignmentRepo.InsertAsync(new EmployeeAssignment(_guidGenerator.Create(), null, AttendanceTestData.EmployeeAId,
            highGroupId, start, null, AssignmentSource.TagRule, highRuleId), autoSave: true);

        await _tags.RemoveMemberAsync(highTag.Id, memberId);

        // 生效于过去的分配只能关到昨天保住历史，走的是关闭而非删除；低档规则仍要在今天把人接回来
        (await _assignmentRepo.GetListByRuleAsync(highRuleId)).ShouldHaveSingleItem().ExpiryDate.ShouldBe(today.AddDays(-1));
        (await LiveGroupAsync(lowRuleId, AttendanceTestData.EmployeeAId)).ShouldBe(lowGroupId);
    }

    private const string HighTagName = "夜班工";

    private sealed record RankedPair(Guid HighTagId, Guid LowTagId, Guid HighRuleId, Guid LowRuleId, Guid HighGroupId, Guid LowGroupId);

    /// <summary>张三同时落在高、低两档标签下，低档规则已把他让给高档：他只剩高档规则名下的那一条分配。</summary>
    private async Task<RankedPair> GivenARankedPairCoveringEmployeeAAsync()
    {
        var highGroupId = await CreateGroupAsync("GA");
        var lowGroupId = await CreateGroupAsync("GB");
        var highTag = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = HighTagName, IsActive = true });
        var lowTag = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = "车间全员", IsActive = true });
        var highRuleId = await TagRuleAsync(highTag.Id, highGroupId, tagPriority: 10);
        var lowRuleId = await TagRuleAsync(lowTag.Id, lowGroupId, tagPriority: 0);

        await _tags.AddEmployeesAsync(lowTag.Id, new AddTagEmployeesDto { EmployeeIds = new List<Guid> { AttendanceTestData.EmployeeAId } });
        await _tags.AddEmployeesAsync(highTag.Id, new AddTagEmployeesDto { EmployeeIds = new List<Guid> { AttendanceTestData.EmployeeAId } });

        (await LiveGroupAsync(highRuleId, AttendanceTestData.EmployeeAId)).ShouldBe(highGroupId);
        (await LiveGroupAsync(lowRuleId, AttendanceTestData.EmployeeAId)).ShouldBeNull();

        return new RankedPair(highTag.Id, lowTag.Id, highRuleId, lowRuleId, highGroupId, lowGroupId);
    }

    private async Task<Guid?> LiveGroupAsync(Guid ruleId, Guid employeeId)
    {
        var today = await GetTodayAsync();
        return (await _assignmentRepo.GetListByRuleAsync(ruleId))
            .SingleOrDefault(a => a.EmployeeId == employeeId && a.Overlaps(today, null))?.AttendanceGroupId;
    }

    private async Task<List<(Guid Id, Guid GroupId, DateOnly From, DateOnly? To)>> SnapshotAsync(Guid employeeId)
        => (await _assignmentRepo.GetListByEmployeesInRangeAsync(new List<Guid> { employeeId }, DateOnly.MinValue, DateOnly.MaxValue))
            .Select(a => (a.Id, a.AttendanceGroupId, a.EffectiveDate, a.ExpiryDate))
            .OrderBy(a => a.EffectiveDate).ThenBy(a => a.Id).ToList();

    private async Task<Guid> TagRuleAsync(Guid tagId, Guid groupId, int tagPriority, DateOnly? effectiveDate = null)
    {
        var rule = AssignmentRule.ForTag(_guidGenerator.Create(), null, groupId, tagId, effectiveDate ?? await GetTodayAsync(), null, tagPriority);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        return rule.Id;
    }

    private async Task<Guid> CreateGroupAsync(string code)
    {
        var shift = await _shiftAppService.CreateAsync(new CreateUpdateShiftDto
        {
            Code = code + "-ST", Name = code, Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } },
            LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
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
}

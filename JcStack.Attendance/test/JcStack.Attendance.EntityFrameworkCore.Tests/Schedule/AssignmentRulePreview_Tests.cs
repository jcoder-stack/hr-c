using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Settings;
using Shouldly;
using Volo.Abp.Guids;
using Volo.Abp.Settings;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class AssignmentRulePreview_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IAssignmentRuleAppService _rules;
    private readonly IAssignmentRuleRepository _ruleRepo;
    private readonly IEmployeeTagRepository _tagRepo;
    private readonly IEmployeeTagMemberRepository _memberRepo;
    private readonly IAttendanceGroupAppService _groupAppService;
    private readonly IShiftAppService _shiftAppService;
    private readonly IDepartmentRepository _departmentRepo;
    private readonly IEmployeeRepository _employeeRepo;
    private readonly IGuidGenerator _guidGenerator;

    public AssignmentRulePreview_Tests()
    {
        _rules = GetRequiredService<IAssignmentRuleAppService>();
        _ruleRepo = GetRequiredService<IAssignmentRuleRepository>();
        _tagRepo = GetRequiredService<IEmployeeTagRepository>();
        _memberRepo = GetRequiredService<IEmployeeTagMemberRepository>();
        _groupAppService = GetRequiredService<IAttendanceGroupAppService>();
        _shiftAppService = GetRequiredService<IShiftAppService>();
        _departmentRepo = GetRequiredService<IDepartmentRepository>();
        _employeeRepo = GetRequiredService<IEmployeeRepository>();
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

    /// <summary>两个标签各点名同一名员工，两条标签规则同档、指向不同考勤组——同档又不同组，谁也不占。</summary>
    private async Task<(AssignmentRule Winner, AssignmentRule Loser)> GivenTwoConflictingTagRulesAsync()
    {
        var today = await GetTodayAsync();
        var groupOneId = await CreateGroupAsync("PREVIEW-G1");
        var groupTwoId = await CreateGroupAsync("PREVIEW-G2");

        var tagOne = new EmployeeTag(_guidGenerator.Create(), null, "PREVIEW-TAG1");
        await _tagRepo.InsertAsync(tagOne, autoSave: true);
        await _memberRepo.InsertAsync(EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, tagOne.Id, AttendanceTestData.EmployeeAId), autoSave: true);

        var tagTwo = new EmployeeTag(_guidGenerator.Create(), null, "PREVIEW-TAG2");
        await _tagRepo.InsertAsync(tagTwo, autoSave: true);
        await _memberRepo.InsertAsync(EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, tagTwo.Id, AttendanceTestData.EmployeeAId), autoSave: true);

        var winner = AssignmentRule.ForTag(_guidGenerator.Create(), null, groupOneId, tagOne.Id, today, null, priority: 1);
        await _ruleRepo.InsertAsync(winner, autoSave: true);
        var loser = AssignmentRule.ForTag(_guidGenerator.Create(), null, groupTwoId, tagTwo.Id, today, null, priority: 1);
        await _ruleRepo.InsertAsync(loser, autoSave: true);

        return (winner, loser);
    }

    private async Task<EmployeeTag> TagCoveringEmployeeAsync(string name, Guid employeeId)
    {
        var tag = new EmployeeTag(_guidGenerator.Create(), null, name);
        await _tagRepo.InsertAsync(tag, autoSave: true);
        await _memberRepo.InsertAsync(EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, tag.Id, employeeId), autoSave: true);
        return tag;
    }

    private async Task<AssignmentRule> TagRuleAsync(Guid tagId, Guid groupId, int priority, DateOnly effectiveDate)
    {
        var rule = AssignmentRule.ForTag(_guidGenerator.Create(), null, groupId, tagId, effectiveDate, null, priority);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        return rule;
    }

    [Fact]
    public async Task Preview_Prioritise_Should_Resolve_A_Three_Way_Same_Priority_Conflict()
    {
        // A/B/C 同档、指向不同组，都覆盖同一员工。只提升 A 高于 B，但优先级是序数——
        // 对 B 而言 A 同时高于自己，B 该对这个人整条让位，而不是仍卡在跟 C 的同档冲突上
        var today = await GetTodayAsync();
        var groupAId = await CreateGroupAsync("PREVIEW-3W-A");
        var groupBId = await CreateGroupAsync("PREVIEW-3W-B");
        var groupCId = await CreateGroupAsync("PREVIEW-3W-C");

        var tagA = await TagCoveringEmployeeAsync("PREVIEW-3W-TAGA", AttendanceTestData.EmployeeAId);
        var tagB = await TagCoveringEmployeeAsync("PREVIEW-3W-TAGB", AttendanceTestData.EmployeeAId);
        var tagC = await TagCoveringEmployeeAsync("PREVIEW-3W-TAGC", AttendanceTestData.EmployeeAId);

        var ruleA = await TagRuleAsync(tagA.Id, groupAId, priority: 1, today);
        var ruleB = await TagRuleAsync(tagB.Id, groupBId, priority: 1, today);
        await TagRuleAsync(tagC.Id, groupCId, priority: 1, today);

        var afterFix = await _rules.PreviewPrioritiseAboveAsync(ruleA.Id, new PrioritiseRuleDto { BelowRuleId = ruleB.Id });

        afterFix.Conflicts.ShouldNotContain(c => c.EmployeeId == AttendanceTestData.EmployeeAId);
    }

    [Fact]
    public async Task Preview_Prioritise_Should_Report_The_Assignment_It_Would_Take_Back_From_Below()
    {
        // below 先干净对账、给员工建出分配，之后才有规则与它同档形成冲突——这是冲突的典型成因，
        // 不是「一开始就冲突、没有存量分配」。提升本规则的预览必须能看到这条要被收回的分配
        var today = await GetTodayAsync();
        var belowGroupId = await CreateGroupAsync("PREVIEW-STALE-BELOW");
        var winnerGroupId = await CreateGroupAsync("PREVIEW-STALE-WINNER");

        var belowTag = await TagCoveringEmployeeAsync("PREVIEW-STALE-BELOW-TAG", AttendanceTestData.EmployeeAId);
        var below = await TagRuleAsync(belowTag.Id, belowGroupId, priority: 1, today);
        await _rules.ExpandAsync(below.Id);

        var winnerTag = await TagCoveringEmployeeAsync("PREVIEW-STALE-WINNER-TAG", AttendanceTestData.EmployeeAId);
        var winner = await TagRuleAsync(winnerTag.Id, winnerGroupId, priority: 1, today);

        var plan = await _rules.PreviewPrioritiseAboveAsync(winner.Id, new PrioritiseRuleDto { BelowRuleId = below.Id });

        // 这条存量分配被本规则接手，去向是 winner 的组——只应该出现一次，不该在 below 那边又报一遍「让位撤销」
        plan.Changes.Count(c => c.EmployeeId == AttendanceTestData.EmployeeAId && c.FromGroupId == belowGroupId).ShouldBe(1);
        plan.Changes.ShouldContain(c => c.EmployeeId == AttendanceTestData.EmployeeAId && c.FromGroupId == belowGroupId && c.ToGroupId == winnerGroupId);
        plan.Changes.Where(c => c.EmployeeId == AttendanceTestData.EmployeeAId).ShouldAllBe(c => c.WeComAccount == AttendanceTestData.EmployeeAWeComId);
    }

    [Fact]
    public async Task Prioritise_And_Exclusion_Previews_Resolve_The_Conflict_Without_Saving_Anything()
    {
        var (winner, loser) = await GivenTwoConflictingTagRulesAsync();
        var before = (await _ruleRepo.GetAsync(winner.Id)).Priority;

        var beforeFix = await _rules.PreviewExpandAsync(winner.Id);
        beforeFix.Conflicts.Single(c => c.EmployeeId == AttendanceTestData.EmployeeAId).WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);

        // 调高优先级正是为了消掉同档冲突
        (await _rules.PreviewPrioritiseAboveAsync(winner.Id, new PrioritiseRuleDto { BelowRuleId = loser.Id })).Conflicts.ShouldBeEmpty();
        // 排除掉冲突的人之后，本规则就不再为他报冲突
        (await _rules.PreviewAddExclusionAsync(winner.Id, new RuleExclusionDto { EmployeeId = AttendanceTestData.EmployeeAId }))
            .Conflicts.ShouldNotContain(c => c.EmployeeId == AttendanceTestData.EmployeeAId);

        var stored = await _ruleRepo.GetAsync(winner.Id);
        stored.Priority.ShouldBe(before);
        stored.ExcludedEmployeeIds.ShouldNotContain(AttendanceTestData.EmployeeAId);
    }

    [Fact]
    public async Task Preview_Save_Reports_How_Many_More_Specific_Rules_It_Would_Override()
    {
        // 子部门已有更具体的规则 C（优先级 0）；预览保存父部门、含下级、优先级更高的规则 P——
        // P 压过 C 是保存后才会发生的事，预览必须先把这一条报出来
        var today = await GetTodayAsync();
        var center = _guidGenerator.Create();
        var dqa = _guidGenerator.Create();
        await _departmentRepo.InsertAsync(new Department(center, "PREVIEW-OVR-CENTER"), autoSave: true);
        await _departmentRepo.InsertAsync(new Department(dqa, "PREVIEW-OVR-DQA", center), autoSave: true);

        var member = new Employee(_guidGenerator.Create(), null, "PREVIEW-OVR-X");
        member.SetDepartments(new[] { (dqa, "PREVIEW-OVR-DQA") }, _guidGenerator.Create);
        await _employeeRepo.InsertAsync(member, autoSave: true);

        var childGroupId = await CreateGroupAsync("PREVIEW-OVR-CHILD");
        var parentGroupId = await CreateGroupAsync("PREVIEW-OVR-PARENT");
        var child = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, childGroupId, dqa, includeSubDepartments: false, today, null, priority: 0);
        await _ruleRepo.InsertAsync(child, autoSave: true);

        var plan = await _rules.PreviewSaveAsync(new PreviewAssignmentRuleDto
        {
            AttendanceGroupId = parentGroupId,
            DepartmentId = center,
            IncludeSubDepartments = true,
            EffectiveDate = today,
            Priority = 1
        });

        plan.OverriddenMoreSpecificRules.ShouldBe(1);
    }

    [Fact]
    public async Task Preview_Save_Reports_The_New_Conflicts_It_Would_Add()
    {
        // 员工同时在 DQA 部与检测中心两个分支下；已有规则挂在 DQA 部，预览保存同档、指向不同组、挂在检测中心的新规则——
        // 两条同档不同组的部门规则同时覆盖这个人，谁也不占，这是保存后才会出现的冲突
        var today = await GetTodayAsync();
        var center = _guidGenerator.Create();
        var dqa = _guidGenerator.Create();
        var lab = _guidGenerator.Create();
        await _departmentRepo.InsertAsync(new Department(center, "PREVIEW-CFT-CENTER"), autoSave: true);
        await _departmentRepo.InsertAsync(new Department(dqa, "PREVIEW-CFT-DQA", center), autoSave: true);
        await _departmentRepo.InsertAsync(new Department(lab, "PREVIEW-CFT-LAB"), autoSave: true);

        var sharedEmployeeId = _guidGenerator.Create();
        var shared = new Employee(sharedEmployeeId, null, "PREVIEW-CFT-X");
        shared.SetDepartments(new[] { (dqa, "PREVIEW-CFT-DQA"), (lab, "PREVIEW-CFT-LAB") }, _guidGenerator.Create);
        await _employeeRepo.InsertAsync(shared, autoSave: true);

        var dqaGroupId = await CreateGroupAsync("PREVIEW-CFT-G1");
        var dqaRule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, dqaGroupId, dqa, includeSubDepartments: false, today, null, priority: 0);
        await _ruleRepo.InsertAsync(dqaRule, autoSave: true);

        var labGroupId = await CreateGroupAsync("PREVIEW-CFT-G2");
        var plan = await _rules.PreviewSaveAsync(new PreviewAssignmentRuleDto
        {
            AttendanceGroupId = labGroupId,
            DepartmentId = lab,
            IncludeSubDepartments = false,
            EffectiveDate = today,
            Priority = 0
        });

        plan.NewConflictEmployees.ShouldBe(1);
        plan.Conflicts.ShouldContain(c => c.EmployeeId == sharedEmployeeId);
    }

    [Fact]
    public async Task Preview_Save_Counts_A_Conflict_That_Replaces_An_Old_One_As_New()
    {
        // X 在 DQA 部与检测中心，Z 在 DQA 部与运维部；DQA 部已有规则。库里的规则挂在检测中心、与 X 冲突，
        // 改挂到运维部后 X 的冲突消失、Z 的冲突出现——人数不变，但 Z 是这次改动新增的
        var today = await GetTodayAsync();
        var dqa = _guidGenerator.Create();
        var lab = _guidGenerator.Create();
        var ops = _guidGenerator.Create();
        await _departmentRepo.InsertAsync(new Department(dqa, "PREVIEW-SWAP-DQA"), autoSave: true);
        await _departmentRepo.InsertAsync(new Department(lab, "PREVIEW-SWAP-LAB"), autoSave: true);
        await _departmentRepo.InsertAsync(new Department(ops, "PREVIEW-SWAP-OPS"), autoSave: true);

        var x = new Employee(_guidGenerator.Create(), null, "PREVIEW-SWAP-X");
        x.SetDepartments(new[] { (dqa, "PREVIEW-SWAP-DQA"), (lab, "PREVIEW-SWAP-LAB") }, _guidGenerator.Create);
        await _employeeRepo.InsertAsync(x, autoSave: true);
        var z = new Employee(_guidGenerator.Create(), null, "PREVIEW-SWAP-Z");
        z.SetDepartments(new[] { (dqa, "PREVIEW-SWAP-DQA"), (ops, "PREVIEW-SWAP-OPS") }, _guidGenerator.Create);
        await _employeeRepo.InsertAsync(z, autoSave: true);

        var dqaRule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, await CreateGroupAsync("PREVIEW-SWAP-G1"), dqa, includeSubDepartments: false, today, null, priority: 0);
        await _ruleRepo.InsertAsync(dqaRule, autoSave: true);
        var movedGroupId = await CreateGroupAsync("PREVIEW-SWAP-G2");
        var moved = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, movedGroupId, lab, includeSubDepartments: false, today, null, priority: 0);
        await _ruleRepo.InsertAsync(moved, autoSave: true);

        var plan = await _rules.PreviewSaveAsync(new PreviewAssignmentRuleDto
        {
            Id = moved.Id,
            AttendanceGroupId = movedGroupId,
            DepartmentId = ops,
            IncludeSubDepartments = false,
            EffectiveDate = today,
            Priority = 0
        });

        plan.Conflicts.Select(c => c.EmployeeId).Distinct().ShouldBe(new[] { z.Id });
        plan.NewConflictEmployees.ShouldBe(1);
    }

    /// <summary>新建一条十天的标签规则覆盖员工 A 与 B；各自的 higher 是预览前已有的分配，返回两人的新建行。</summary>
    private async Task<(PlannedChangeDto A, PlannedChangeDto B)> PreviewTenDayTagRuleAsync(string code,
        (AssignmentSource Source, int FromOffset, int? ToOffset)[] higherA, (AssignmentSource Source, int FromOffset, int? ToOffset)[] higherB)
    {
        var today = await GetTodayAsync();
        var assignments = GetRequiredService<IEmployeeAssignmentRepository>();
        var otherGroupId = await CreateGroupAsync(code + "-OTHER");
        foreach (var (employeeId, higher) in new[] { (AttendanceTestData.EmployeeAId, higherA), (AttendanceTestData.EmployeeBId, higherB) })
        foreach (var (source, fromOffset, toOffset) in higher)
            await assignments.InsertAsync(new EmployeeAssignment(_guidGenerator.Create(), null, employeeId, otherGroupId,
                today.AddDays(fromOffset), toOffset is { } to ? today.AddDays(to) : null, source, ruleId: null), autoSave: true);

        var tag = await TagCoveringEmployeeAsync(code + "-TAG", AttendanceTestData.EmployeeAId);
        await _memberRepo.InsertAsync(EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, tag.Id, AttendanceTestData.EmployeeBId), autoSave: true);
        var plan = await _rules.PreviewSaveAsync(new PreviewAssignmentRuleDto
        {
            AttendanceGroupId = await CreateGroupAsync(code),
            TagId = tag.Id,
            EffectiveDate = today,
            ExpiryDate = today.AddDays(9)
        });
        var created = plan.Changes.Where(c => c.Kind == PlannedChangeKind.Create).ToList();
        return (created.Single(c => c.EmployeeId == AttendanceTestData.EmployeeAId), created.Single(c => c.EmployeeId == AttendanceTestData.EmployeeBId));
    }

    [Fact]
    public async Task Preview_Marks_A_Row_Fully_Covered_By_The_Roster_And_Leaves_Lower_Sources_Unmarked()
    {
        // 部门规则排在标签规则之下，压不住标签规则的分配
        var (full, none) = await PreviewTenDayTagRuleAsync("PREVIEW-SHADOW-FULL",
            [(AssignmentSource.Roster, -5, 20)], [(AssignmentSource.DepartmentRule, -5, 20)]);

        full.ShadowedBy.ShouldBe(AssignmentSource.Roster);
        full.ShadowedDays.ShouldBe(10);
        full.ShadowedFully.ShouldBeTrue();
        none.ShadowedBy.ShouldBeNull();
        none.ShadowedDays.ShouldBe(0);
        none.ShadowedFully.ShouldBeFalse();
    }

    [Fact]
    public async Task Preview_Counts_Only_The_Covered_Days_Once_And_Prefers_Manual()
    {
        // 手工与花名册重叠的日子只算一次：天数是这一行里被更高来源接管的日子，不是分配条数相加
        var (half, mix) = await PreviewTenDayTagRuleAsync("PREVIEW-SHADOW-HALF",
            [(AssignmentSource.Roster, 0, 4)], [(AssignmentSource.Roster, 0, 5), (AssignmentSource.Manual, 3, null)]);

        half.ShadowedBy.ShouldBe(AssignmentSource.Roster);
        half.ShadowedDays.ShouldBe(5);
        half.ShadowedFully.ShouldBeFalse();
        mix.ShadowedBy.ShouldBe(AssignmentSource.Manual);
        mix.ShadowedDays.ShouldBe(10);
        mix.ShadowedFully.ShouldBeTrue();
    }

    [Fact]
    public async Task Preview_Judges_Open_Ended_And_Far_Ending_Rows_Only_Up_To_The_Schedule_Horizon()
    {
        // 地平线之后没有排班，花名册覆盖到地平线就等于整段接管
        var today = await GetTodayAsync();
        var horizon = today.AddMonths(await GetRequiredService<ISettingProvider>().GetAsync<int>(AttendanceSettings.ScheduleHorizonMonths));
        await InsertAssignmentAsync(await CreateGroupAsync("PREVIEW-SHADOW-OPEN-OTHER"), today.AddDays(-5), horizon.AddDays(10), AssignmentSource.Roster);
        var tag = await TagCoveringEmployeeAsync("PREVIEW-SHADOW-OPEN-TAG", AttendanceTestData.EmployeeAId);

        foreach (var expiry in new DateOnly?[] { null, horizon.AddYears(1) })
        {
            var plan = await _rules.PreviewSaveAsync(new PreviewAssignmentRuleDto
            {
                AttendanceGroupId = await CreateGroupAsync("PREVIEW-SHADOW-OPEN" + expiry?.Year), TagId = tag.Id, EffectiveDate = today, ExpiryDate = expiry
            });

            var row = plan.Changes.Single(c => c.Kind == PlannedChangeKind.Create);
            row.ShadowedBy.ShouldBe(AssignmentSource.Roster);
            row.ShadowedFully.ShouldBeTrue();
        }
    }

    /// <summary>员工已由一条不失效的标签规则展开出分配，预览把这条规则改成 <c>今天 + 9</c> 天失效：变化的是第 10 天起被收回的那段。</summary>
    private async Task<PlannedChangeDto> PreviewShorteningAsync(string code, Guid employeeId, int rosterFromOffset, int? rosterToOffset)
    {
        var today = await GetTodayAsync();
        var groupId = await CreateGroupAsync(code);
        var tag = await TagCoveringEmployeeAsync(code + "-TAG", employeeId);
        var rule = await TagRuleAsync(tag.Id, groupId, priority: 0, today);
        await _rules.ExpandAsync(rule.Id);
        await GetRequiredService<IEmployeeAssignmentRepository>().InsertAsync(new EmployeeAssignment(_guidGenerator.Create(), null, employeeId,
            await CreateGroupAsync(code + "-OTHER"), today.AddDays(rosterFromOffset), rosterToOffset is { } to ? today.AddDays(to) : null, AssignmentSource.Roster, ruleId: null), autoSave: true);

        var plan = await _rules.PreviewSaveAsync(new PreviewAssignmentRuleDto
        {
            Id = rule.Id, AttendanceGroupId = groupId, TagId = tag.Id, EffectiveDate = today, ExpiryDate = today.AddDays(9)
        });
        var row = plan.Changes.Single(c => c.Kind == PlannedChangeKind.UpdateExpiry);
        row.To.ShouldBe(today.AddDays(9));
        return row;
    }

    [Fact]
    public async Task Preview_Shortening_Judges_Only_The_Days_Taken_Back()
    {
        // 留下的前十天没有花名册，收回的那段整段由花名册接管——这次改动不会让这个人换组
        var whole = await PreviewShorteningAsync("PREVIEW-SHADOW-CUT", AttendanceTestData.EmployeeAId, 10, null);
        whole.ShadowedBy.ShouldBe(AssignmentSource.Roster);
        whole.ShadowedFully.ShouldBeTrue();

        var part = await PreviewShorteningAsync("PREVIEW-SHADOW-CUT-PART", AttendanceTestData.EmployeeBId, 10, 40);
        part.ShadowedBy.ShouldBe(AssignmentSource.Roster);
        part.ShadowedDays.ShouldBe(31);
        part.ShadowedFully.ShouldBeFalse();
    }

    private async Task InsertAssignmentAsync(Guid groupId, DateOnly from, DateOnly? to, AssignmentSource source, Guid? ruleId = null)
        => await GetRequiredService<IEmployeeAssignmentRepository>().InsertAsync(new EmployeeAssignment(_guidGenerator.Create(), null, AttendanceTestData.EmployeeAId,
            groupId, from, to, source, ruleId), autoSave: true);

    [Fact]
    public async Task Preview_Exclusion_Judges_The_Removed_Tail()
    {
        // 规则分配十天前就生效、不失效；花名册从今天起不失效。排除收回的是今天起的那段，整段由花名册接管
        var today = await GetTodayAsync();
        var groupId = await CreateGroupAsync("PREVIEW-SHADOW-EXCL");
        var tag = await TagCoveringEmployeeAsync("PREVIEW-SHADOW-EXCL-TAG", AttendanceTestData.EmployeeAId);
        var rule = await TagRuleAsync(tag.Id, groupId, priority: 0, today.AddDays(-10));
        await InsertAssignmentAsync(groupId, today.AddDays(-10), null, AssignmentSource.TagRule, rule.Id);
        await InsertAssignmentAsync(await CreateGroupAsync("PREVIEW-SHADOW-EXCL-OTHER"), today, null, AssignmentSource.Roster);

        var plan = await _rules.PreviewAddExclusionAsync(rule.Id, new RuleExclusionDto { EmployeeId = AttendanceTestData.EmployeeAId });

        var row = plan.Changes.Single(c => c.Kind == PlannedChangeKind.Close);
        row.To.ShouldBe(today.AddDays(-1));
        row.ShadowedBy.ShouldBe(AssignmentSource.Roster);
        row.ShadowedFully.ShouldBeTrue();
    }

}

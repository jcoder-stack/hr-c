using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using Shouldly;
using Volo.Abp.Guids;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class AssignmentRuleExpander_Hypothetical_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly AssignmentRuleExpander _expander;
    private readonly IAssignmentRuleRepository _ruleRepo;
    private readonly IEmployeeTagRepository _tagRepo;
    private readonly IEmployeeTagMemberRepository _memberRepo;
    private readonly IEmployeeRepository _employeeRepo;
    private readonly IAttendanceGroupAppService _groupAppService;
    private readonly IShiftAppService _shiftAppService;
    private readonly IGuidGenerator _guidGenerator;

    private static readonly DateOnly RuleStart = new(2026, 1, 1);

    public AssignmentRuleExpander_Hypothetical_Tests()
    {
        _expander = GetRequiredService<AssignmentRuleExpander>();
        _ruleRepo = GetRequiredService<IAssignmentRuleRepository>();
        _tagRepo = GetRequiredService<IEmployeeTagRepository>();
        _memberRepo = GetRequiredService<IEmployeeTagMemberRepository>();
        _employeeRepo = GetRequiredService<IEmployeeRepository>();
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

    private async Task<EmployeeTag> TagAsync(string name)
    {
        var tag = new EmployeeTag(_guidGenerator.Create(), null, name);
        await _tagRepo.InsertAsync(tag, autoSave: true);
        return tag;
    }

    private async Task<AssignmentRule> TagRuleAsync(Guid tagId, Guid groupId)
    {
        var rule = AssignmentRule.ForTag(_guidGenerator.Create(), null, groupId, tagId, RuleStart, null, priority: 0);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        return rule;
    }

    [Fact]
    public async Task Plan_Should_Use_The_Hypothetical_Members_Instead_Of_The_Stored_Ones()
    {
        // 库里这个标签一个成员都没有；假设态里把员工 A 放进去
        var tag = await TagAsync("夜班工");
        var rule = await TagRuleAsync(tag.Id, await CreateGroupAsync("HYP-A"));
        var employeeA = await _employeeRepo.GetAsync(AttendanceTestData.EmployeeAId);

        var plan = await _expander.PlanAsync(rule, new TagMembershipOverride(tag.Id, new[] { employeeA }), await GetTodayAsync());

        plan.Changes.ShouldContain(c => c.EmployeeId == AttendanceTestData.EmployeeAId);
    }

    [Fact]
    public async Task Plan_Should_Not_Persist_Anything()
    {
        var tag = await TagAsync("夜班工2");
        var rule = await TagRuleAsync(tag.Id, await CreateGroupAsync("HYP-B"));
        var employeeA = await _employeeRepo.GetAsync(AttendanceTestData.EmployeeAId);

        await _expander.PlanAsync(rule, new TagMembershipOverride(tag.Id, new[] { employeeA }), await GetTodayAsync());

        // 预览不能把假设的成员写进库
        (await _memberRepo.GetListByTagAsync(tag.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Plan_Should_Apply_The_Override_When_Resolving_Other_Rules_Overlap()
    {
        // 覆盖发生在「其它规则」指向的标签上（AnalyseTagOverlapAsync 那一处），
        // 不是本规则自己的标签（ResolveScopeAsync 那一处）——两处都要走覆盖，这里专门验证第二处
        var employeeA = await _employeeRepo.GetAsync(AttendanceTestData.EmployeeAId);

        var mineTag = await TagAsync("乙组");
        await _memberRepo.InsertAsync(EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, mineTag.Id, AttendanceTestData.EmployeeAId), autoSave: true);
        var mine = await TagRuleAsync(mineTag.Id, await CreateGroupAsync("HYP-C1"));

        // 库里这个标签是空的；假设态把员工 A 也放进去，制造与 mine 规则的同档冲突
        var otherTag = await TagAsync("甲组");
        await TagRuleAsync(otherTag.Id, await CreateGroupAsync("HYP-C2"));

        var plan = await _expander.PlanAsync(mine, new TagMembershipOverride(otherTag.Id, new[] { employeeA }), await GetTodayAsync());

        var conflict = plan.Conflicts.ShouldHaveSingleItem();
        conflict.EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
    }

    [Fact]
    public async Task PlanForTagAsync_Should_Aggregate_The_Plans_Of_Every_Rule_Pointing_At_The_Tag()
    {
        // 两条规则指向同一个标签、同档但组不同：假设态把员工 A 放进这个标签后，两条规则应当同时看到冲突
        var employeeA = await _employeeRepo.GetAsync(AttendanceTestData.EmployeeAId);
        var tag = await TagAsync("丙组");
        var ruleOne = await TagRuleAsync(tag.Id, await CreateGroupAsync("HYP-D1"));
        var ruleTwo = await TagRuleAsync(tag.Id, await CreateGroupAsync("HYP-D2"));

        var plan = await _expander.PlanForTagAsync(tag.Id, new TagMembershipOverride(tag.Id, new[] { employeeA }), await GetTodayAsync());

        plan.RuleId.ShouldBe(Guid.Empty);
        plan.Changes.ShouldBeEmpty();
        // 两条规则各自算出一份冲突（各自视角下"我 + 对方"），聚合后按规则出现两条，都指向同一个员工
        plan.Conflicts.Count.ShouldBe(2);
        plan.Conflicts.ShouldAllBe(c => c.EmployeeId == AttendanceTestData.EmployeeAId);
        plan.Conflicts.SelectMany(c => c.RuleIds).Distinct().ShouldBe(new[] { ruleOne.Id, ruleTwo.Id }, ignoreOrder: true);
    }
}

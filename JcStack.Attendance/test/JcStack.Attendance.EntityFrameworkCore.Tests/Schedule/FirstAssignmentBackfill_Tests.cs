using System;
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

/// <summary>测试时钟冻结在 2026-01-15。新人 X 同属 DQA部 与检测中心，登记了入职日、从未有过分配：
/// 回填到入职日时不进封账周期，也不占别的规则管辖或冲突的日子，且与同一批里规则的执行顺序无关。</summary>
public class FirstAssignmentBackfill_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly RuleStart = new(2026, 1, 1);
    private static readonly DateOnly Today = new(2026, 1, 15);
    private static readonly DateOnly Yesterday = Today.AddDays(-1);

    private readonly AssignmentRuleExpander _expander;
    private readonly AssignmentRuleDateWorker _worker;
    private readonly IAssignmentRuleAppService _ruleAppService;
    private readonly IAssignmentRuleRepository _ruleRepo;
    private readonly IEmployeeAssignmentRepository _assignmentRepo;
    private readonly IDepartmentRepository _departmentRepo;
    private readonly IEmployeeRepository _employeeRepo;
    private readonly IAttendancePeriodRepository _periodRepo;
    private readonly IEmployeeTagRepository _tagRepo;
    private readonly IEmployeeTagMemberRepository _tagMemberRepo;
    private readonly IAttendanceGroupAppService _groupAppService;
    private readonly IShiftAppService _shiftAppService;
    private readonly IGuidGenerator _guidGenerator;

    private readonly Guid _dqa = Guid.NewGuid();
    private readonly Guid _lab = Guid.NewGuid();
    private readonly Guid _x = Guid.NewGuid();

    public FirstAssignmentBackfill_Tests()
    {
        _expander = GetRequiredService<AssignmentRuleExpander>();
        _worker = GetRequiredService<AssignmentRuleDateWorker>();
        _ruleAppService = GetRequiredService<IAssignmentRuleAppService>();
        _ruleRepo = GetRequiredService<IAssignmentRuleRepository>();
        _assignmentRepo = GetRequiredService<IEmployeeAssignmentRepository>();
        _departmentRepo = GetRequiredService<IDepartmentRepository>();
        _employeeRepo = GetRequiredService<IEmployeeRepository>();
        _periodRepo = GetRequiredService<IAttendancePeriodRepository>();
        _tagRepo = GetRequiredService<IEmployeeTagRepository>();
        _tagMemberRepo = GetRequiredService<IEmployeeTagMemberRepository>();
        _groupAppService = GetRequiredService<IAttendanceGroupAppService>();
        _shiftAppService = GetRequiredService<IShiftAppService>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    private async Task GivenNewcomerAsync(DateOnly hireDate)
    {
        await WithUnitOfWorkAsync(async () =>
        {
            await _departmentRepo.InsertAsync(new Department(_dqa, "DQA部"), autoSave: true);
            await _departmentRepo.InsertAsync(new Department(_lab, "检测中心"), autoSave: true);
            var x = new Employee(_x, null, "员工X");
            x.SetDepartments(new[] { (_dqa, "DQA部"), (_lab, "检测中心") }, Guid.NewGuid);
            x.CorrectHireDate(hireDate);
            await _employeeRepo.InsertAsync(x, autoSave: true);
        });
    }

    private async Task<AssignmentRule> RuleAsync(Guid departmentId, int priority, DateOnly? effective = null, DateOnly? expiry = null, Guid? groupId = null)
    {
        var rule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, groupId ?? Guid.NewGuid(), departmentId, false, effective ?? RuleStart, expiry, priority);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        return rule;
    }

    private async Task<EmployeeAssignment> HeldByAsync(AssignmentRule rule)
        => (await _assignmentRepo.GetListByEmployeeAsync(_x)).Where(a => a.RuleId == rule.Id).ShouldHaveSingleItem();

    [Fact]
    public async Task A_Newcomers_Backfill_Never_Reaches_Into_A_Closed_Period()
    {
        await GivenNewcomerAsync(new DateOnly(2025, 11, 10));
        var dqa = await RuleAsync(_dqa, priority: 0, effective: new DateOnly(2025, 11, 1));
        var december = new AttendancePeriod(Guid.NewGuid(), null, "2025-12", new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31));
        december.Close(null, DateTime.UtcNow, 480);
        await WithUnitOfWorkAsync(() => _periodRepo.InsertAsync(december, autoSave: true));

        await WithUnitOfWorkAsync(() => _expander.ExpandAsync(dqa));

        (await HeldByAsync(dqa)).EffectiveDate.ShouldBe(new DateOnly(2026, 1, 1));
    }

    /// <summary>检测中心的规则与 DQA 同档、指向不同组，01-09 失效：那几天 X 冲突，谁也不该给他分配。</summary>
    [Fact]
    public async Task A_Newcomers_Backfill_Skips_A_Past_Same_Priority_Conflict()
    {
        await GivenNewcomerAsync(new DateOnly(2026, 1, 2));
        var dqa = await RuleAsync(_dqa, priority: 0);
        await RuleAsync(_lab, priority: 0, expiry: new DateOnly(2026, 1, 9));

        await WithUnitOfWorkAsync(() => _expander.ExpandAsync(dqa));

        (await HeldByAsync(dqa)).EffectiveDate.ShouldBe(new DateOnly(2026, 1, 10));
    }

    [Fact]
    public async Task A_Newcomers_Backfill_Skips_The_Days_A_Higher_Tag_Rule_Governed()
    {
        await GivenNewcomerAsync(new DateOnly(2026, 1, 2));
        var kept = await TagRuleAsync("甲", priority: 0, expiry: null);
        await TagRuleAsync("乙", priority: 1, expiry: new DateOnly(2026, 1, 9));

        await WithUnitOfWorkAsync(() => _expander.ExpandAsync(kept));

        (await HeldByAsync(kept)).EffectiveDate.ShouldBe(new DateOnly(2026, 1, 10));
    }

    private async Task<AssignmentRule> TagRuleAsync(string name, int priority, DateOnly? expiry)
    {
        var tag = new EmployeeTag(_guidGenerator.Create(), null, name);
        await _tagRepo.InsertAsync(tag, autoSave: true);
        await _tagMemberRepo.InsertAsync(EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, tag.Id, _x), autoSave: true);
        var rule = AssignmentRule.ForTag(_guidGenerator.Create(), null, Guid.NewGuid(), tag.Id, RuleStart, expiry, priority);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        return rule;
    }

    /// <summary>检测中心的高优先级规则今天才生效。即使它先建出今天起的分配，X 入职以来的日子仍归 DQA、到昨天为止。</summary>
    [Fact]
    public async Task A_Newcomer_Cut_Off_Today_Keeps_The_Days_Before_Even_When_The_Rival_Ran_First()
    {
        await GivenNewcomerAsync(new DateOnly(2026, 1, 5));
        var dqa = await RuleAsync(_dqa, priority: 0);
        var lab = await RuleAsync(_lab, priority: 1, effective: Today);
        await WithUnitOfWorkAsync(() => _expander.ExpandAsync(lab));

        await WithUnitOfWorkAsync(() => _expander.ExpandForEmployeesAsync(new[] { _x }));

        var backfilled = await HeldByAsync(dqa);
        backfilled.EffectiveDate.ShouldBe(new DateOnly(2026, 1, 5));
        backfilled.ExpiryDate.ShouldBe(Yesterday);
        (await HeldByAsync(lab)).EffectiveDate.ShouldBe(Today);
    }

    [Fact]
    public async Task The_Worker_Backfills_A_Newcomer_Cut_Off_Today_Up_To_Yesterday()
    {
        await GivenNewcomerAsync(new DateOnly(2026, 1, 5));
        var dqa = await RuleAsync(_dqa, priority: 0);
        await RuleAsync(_lab, priority: 1, effective: Today);

        await _worker.ReconcileTenantAsync(ServiceProvider, null);

        var backfilled = await HeldByAsync(dqa);
        backfilled.EffectiveDate.ShouldBe(new DateOnly(2026, 1, 5));
        backfilled.ExpiryDate.ShouldBe(Yesterday);
    }

    /// <summary>DQA 的规则早就在，但 X 刚导入、还没被对账；HR 此时新建检测中心的高优先级规则、生效日 01-10。
    /// 01-05..01-09 归 DQA、01-10 起归检测中心，中间不留洞。</summary>
    [Fact]
    public async Task Saving_A_Rule_That_Governs_Part_Of_A_Newcomers_Gap_Leaves_No_Hole()
    {
        await GivenNewcomerAsync(new DateOnly(2026, 1, 5));
        var dqa = await RuleAsync(_dqa, priority: 0);

        var lab = await _ruleAppService.CreateAsync(new CreateUpdateAssignmentRuleDto
        {
            DepartmentId = _lab, AttendanceGroupId = await CreateGroupAsync("NEWCOMER-LAB"), Priority = 1, EffectiveDate = new DateOnly(2026, 1, 10)
        });

        var before = await HeldByAsync(dqa);
        before.EffectiveDate.ShouldBe(new DateOnly(2026, 1, 5));
        before.ExpiryDate.ShouldBe(new DateOnly(2026, 1, 9));
        var after = (await _assignmentRepo.GetListByEmployeeAsync(_x)).Where(a => a.RuleId == lab.Id).ShouldHaveSingleItem();
        after.EffectiveDate.ShouldBe(new DateOnly(2026, 1, 10));
        after.ExpiryDate.ShouldBeNull();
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
}

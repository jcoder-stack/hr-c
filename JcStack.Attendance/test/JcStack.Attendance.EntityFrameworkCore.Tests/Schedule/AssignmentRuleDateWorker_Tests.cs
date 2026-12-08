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

/// <summary>测试时钟冻结在 2026-01-15。X 同时在 DQA部 与检测中心，两条部门规则同档、指向不同组，X 因冲突没有分配。</summary>
public class AssignmentRuleDateWorker_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly RuleStart = new(2026, 1, 1);
    private static readonly DateOnly Today = new(2026, 1, 15);
    private static readonly DateOnly Yesterday = Today.AddDays(-1);

    private readonly AssignmentRuleDateWorker _worker;
    private readonly AssignmentRuleExpander _expander;
    private readonly IAssignmentRuleRepository _ruleRepo;
    private readonly IEmployeeAssignmentRepository _assignmentRepo;
    private readonly IDepartmentRepository _departmentRepo;
    private readonly IEmployeeRepository _employeeRepo;
    private readonly IGuidGenerator _guidGenerator;
    private readonly IShiftRepository _shiftRepo;
    private readonly IAttendanceGroupRepository _groupRepo;
    private readonly IEmployeeDayScheduleRepository _scheduleRepo;
    private readonly IAttendanceDayRepository _dayRepo;
    private readonly IAttendancePeriodRepository _periodRepo;
    private readonly IEmployeeTagRepository _tagRepo;
    private readonly IEmployeeTagMemberRepository _tagMemberRepo;

    private readonly Guid _dqa = Guid.NewGuid();
    private readonly Guid _lab = Guid.NewGuid();
    private readonly Guid _x = Guid.NewGuid();

    public AssignmentRuleDateWorker_Tests()
    {
        _worker = GetRequiredService<AssignmentRuleDateWorker>();
        _expander = GetRequiredService<AssignmentRuleExpander>();
        _ruleRepo = GetRequiredService<IAssignmentRuleRepository>();
        _assignmentRepo = GetRequiredService<IEmployeeAssignmentRepository>();
        _departmentRepo = GetRequiredService<IDepartmentRepository>();
        _employeeRepo = GetRequiredService<IEmployeeRepository>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
        _shiftRepo = GetRequiredService<IShiftRepository>();
        _groupRepo = GetRequiredService<IAttendanceGroupRepository>();
        _scheduleRepo = GetRequiredService<IEmployeeDayScheduleRepository>();
        _dayRepo = GetRequiredService<IAttendanceDayRepository>();
        _periodRepo = GetRequiredService<IAttendancePeriodRepository>();
        _tagRepo = GetRequiredService<IEmployeeTagRepository>();
        _tagMemberRepo = GetRequiredService<IEmployeeTagMemberRepository>();
    }

    private async Task GivenSharedEmployeeAsync()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            await _departmentRepo.InsertAsync(new Department(_dqa, "DQA部"), autoSave: true);
            await _departmentRepo.InsertAsync(new Department(_lab, "检测中心"), autoSave: true);
            var x = new Employee(_x, null, "员工X");
            x.SetDepartments(new[] { (_dqa, "DQA部"), (_lab, "检测中心") }, Guid.NewGuid);
            await _employeeRepo.InsertAsync(x, autoSave: true);
        });
    }

    private async Task<AssignmentRule> RuleAsync(Guid departmentId, Guid groupId, DateOnly? expiry = null, DateOnly? effective = null, int priority = 0)
    {
        var rule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, groupId, departmentId, false, effective ?? RuleStart, expiry, priority);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        return rule;
    }

    /// <summary>漏跑几天后，交还的分配补回到对手失效次日，而不是从运行当天起留下断档。</summary>
    [Fact]
    public async Task A_Rival_Rule_That_Expired_Days_Ago_Hands_The_Employee_Back_From_The_Day_After_Its_Expiry()
        => await HandBackAsync(rivalExpiry: Today.AddDays(-3), expectedStart: Today.AddDays(-2));

    private async Task HandBackAsync(DateOnly rivalExpiry, DateOnly expectedStart)
    {
        await GivenSharedEmployeeAsync();
        var dqaGroup = Guid.NewGuid();
        var dqaRule = await RuleAsync(_dqa, dqaGroup);
        await GivenConflictUntilAsync(dqaRule, rivalExpiry);

        await _worker.ReconcileTenantAsync(ServiceProvider, null);

        var assignment = (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldHaveSingleItem();
        assignment.RuleId.ShouldBe(dqaRule.Id);
        assignment.AttendanceGroupId.ShouldBe(dqaGroup);
        assignment.EffectiveDate.ShouldBe(expectedStart);
    }

    /// <summary>检测中心那条规则在 <paramref name="rivalExpiry"/> 失效；两条规则保存时对手还没到期，X 同档冲突、谁也没分到。</summary>
    private async Task<AssignmentRule> GivenConflictUntilAsync(AssignmentRule dqaRule, DateOnly rivalExpiry, DateOnly? savedOn = null)
    {
        var labRule = await RuleAsync(_lab, Guid.NewGuid(), expiry: rivalExpiry, effective: dqaRule.EffectiveDate);
        var on = savedOn ?? RuleStart.AddDays(4);
        await _expander.ExpandAsync(dqaRule, on);
        await _expander.ExpandAsync(labRule, on);
        (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldBeEmpty();
        return labRule;
    }

    [Fact]
    public async Task Reconciling_On_Rule_Save_Or_By_Hand_Still_Hands_Back_From_Today()
    {
        await GivenSharedEmployeeAsync();
        var dqaRule = await RuleAsync(_dqa, Guid.NewGuid());
        await GivenConflictUntilAsync(dqaRule, Today.AddDays(-3));

        await _expander.ExpandAsync(dqaRule);

        (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldHaveSingleItem().EffectiveDate.ShouldBe(Today);
    }

    /// <summary>X 另有一条手工分配管到 01-12：回填只补它之后的日子，已有分配一天不动。</summary>
    [Fact]
    public async Task The_Backfill_Starts_After_The_Employees_Last_Assignment()
    {
        await GivenSharedEmployeeAsync();
        var dqaRule = await RuleAsync(_dqa, Guid.NewGuid());
        await GivenConflictUntilAsync(dqaRule, Today.AddDays(-5));
        var manualUntil = Today.AddDays(-3);
        await WithUnitOfWorkAsync(() => _assignmentRepo.InsertAsync(
            new EmployeeAssignment(Guid.NewGuid(), null, _x, Guid.NewGuid(), RuleStart, manualUntil, AssignmentSource.Manual, null), autoSave: true));

        await _worker.ReconcileTenantAsync(ServiceProvider, null);

        var assignments = await _assignmentRepo.GetListByEmployeeAsync(_x);
        assignments.Single(a => a.Source == AssignmentSource.Manual).ExpiryDate.ShouldBe(manualUntil);
        assignments.Single(a => a.RuleId == dqaRule.Id).EffectiveDate.ShouldBe(manualUntil.AddDays(1));
    }

    /// <summary>检测中心的规则只在 01-11..01-12 生效，那两天 X 同档冲突不归 DQA 管；回填只补冲突结束之后的日子。</summary>
    [Fact]
    public async Task The_Backfill_Stops_At_A_Rival_Rule_That_Governed_Part_Of_The_Gap()
    {
        await GivenSharedEmployeeAsync();
        var dqaRule = await RuleAsync(_dqa, Guid.NewGuid());
        var rivalFrom = Today.AddDays(-4);
        var rivalUntil = Today.AddDays(-3);
        var labRule = AssignmentRule.ForDepartment(_guidGenerator.Create(), null, Guid.NewGuid(), _lab, false, rivalFrom, rivalUntil, priority: 0);
        await _ruleRepo.InsertAsync(labRule, autoSave: true);
        // 01-08 保存时冲突还在将来：DQA 的分配只管到冲突前一天
        var savedOn = Today.AddDays(-7);
        await _expander.ExpandAsync(dqaRule, savedOn);
        await _expander.ExpandAsync(labRule, savedOn);
        var beforeConflict = (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldHaveSingleItem();
        beforeConflict.ExpiryDate.ShouldBe(rivalFrom.AddDays(-1));

        await _worker.ReconcileTenantAsync(ServiceProvider, null);

        var assignments = await _assignmentRepo.GetListByEmployeeAsync(_x);
        assignments.Count.ShouldBe(2);
        assignments.Single(a => a.Id == beforeConflict.Id).ExpiryDate.ShouldBe(rivalFrom.AddDays(-1));
        assignments.Single(a => a.Id != beforeConflict.Id).EffectiveDate.ShouldBe(rivalUntil.AddDays(1));
    }

    /// <summary>12 月已封账：回填不写进封账周期，从封账结束次日起。</summary>
    [Fact]
    public async Task The_Backfill_Never_Reaches_Into_A_Closed_Period()
    {
        await GivenSharedEmployeeAsync();
        var dqaRule = await RuleAsync(_dqa, Guid.NewGuid(), effective: new DateOnly(2025, 12, 1));
        var labRule = await GivenConflictUntilAsync(dqaRule, new DateOnly(2025, 12, 25), savedOn: new DateOnly(2025, 12, 10));
        var december = new AttendancePeriod(Guid.NewGuid(), null, "2025-12", new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31));
        december.Close(null, DateTime.UtcNow, 480);
        await WithUnitOfWorkAsync(() => _periodRepo.InsertAsync(december, autoSave: true));

        await WithUnitOfWorkAsync(() => _expander.ExpandForRulesAsync(new[] { labRule }, Today, backfillFrom: new DateOnly(2025, 12, 20)));

        (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldHaveSingleItem().EffectiveDate.ShouldBe(december.DateTo.AddDays(1));
    }

    /// <summary>标签规则走自己的重叠分析：同档冲突的对手标签 3 天前到期，回填同样从对手失效次日起。</summary>
    [Fact]
    public async Task A_Tag_Rule_Hand_Back_Is_Backfilled_From_The_Day_After_The_Rivals_Expiry()
    {
        await GivenSharedEmployeeAsync();
        var rivalExpiry = Today.AddDays(-3);
        var kept = await NamedTagRuleAsync("甲", expiry: null);
        var rival = await NamedTagRuleAsync("乙", expiry: rivalExpiry);
        await _expander.ExpandAsync(kept, RuleStart.AddDays(4));
        await _expander.ExpandAsync(rival, RuleStart.AddDays(4));
        (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldBeEmpty();

        await _worker.ReconcileTenantAsync(ServiceProvider, null);

        var assignment = (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldHaveSingleItem();
        assignment.RuleId.ShouldBe(kept.Id);
        assignment.EffectiveDate.ShouldBe(rivalExpiry.AddDays(1));
    }

    private async Task<AssignmentRule> NamedTagRuleAsync(string name, DateOnly? expiry)
    {
        var tag = new EmployeeTag(_guidGenerator.Create(), null, name);
        await _tagRepo.InsertAsync(tag, autoSave: true);
        await _tagMemberRepo.InsertAsync(EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, tag.Id, _x), autoSave: true);
        var rule = AssignmentRule.ForTag(_guidGenerator.Create(), null, Guid.NewGuid(), tag.Id, RuleStart, expiry, priority: 0);
        await _ruleRepo.InsertAsync(rule, autoSave: true);
        return rule;
    }

    /// <summary>补出来的过去日子要有排班和日结果，否则分配补上了、巡检和月报仍然看不到那几天；同一个 today 再对账一次，什么都不该再改、再入队。</summary>
    [Fact]
    public async Task Backfilled_Days_Get_Schedules_And_Day_Results_And_A_Second_Run_Changes_Nothing()
    {
        await GivenSharedEmployeeAsync();
        var dqaRule = await RuleAsync(_dqa, await WeekdayGroupAsync());
        await GivenConflictUntilAsync(dqaRule, Today.AddDays(-3));
        var backfilled = (From: Today.AddDays(-2), To: Yesterday);

        var first = await _worker.ReconcileTenantAsync(ServiceProvider, null);
        first.Changes.ShouldNotBeEmpty();
        var assignmentAfterFirst = (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldHaveSingleItem();
        (await WithUnitOfWorkAsync(() => _scheduleRepo.GetListAsync(_x, backfilled.From, backfilled.To))).Count.ShouldBe(2);
        (await WithUnitOfWorkAsync(() => _dayRepo.GetListAsync(_x, backfilled.From, backfilled.To))).Count.ShouldBe(2);

        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        var second = await _worker.ReconcileTenantAsync(ServiceProvider, null);

        second.Changes.ShouldBeEmpty();
        capture.Captured.ShouldBeEmpty();
        var assignmentAfterSecond = (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldHaveSingleItem();
        (assignmentAfterSecond.Id, assignmentAfterSecond.EffectiveDate, assignmentAfterSecond.ExpiryDate)
            .ShouldBe((assignmentAfterFirst.Id, assignmentAfterFirst.EffectiveDate, assignmentAfterFirst.ExpiryDate));
    }

    /// <summary>周日休息的固定班；01-13、01-14 是周二、周三。</summary>
    private async Task<Guid> WeekdayGroupAsync()
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "FX-" + Guid.NewGuid().ToString("N")[..6], "FX",
            new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(11, 50, 0)), new CheckInSegment(1, new TimeSpan(13, 20, 0), new TimeSpan(17, 30, 0)) }, 0, 0);
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G-" + Guid.NewGuid().ToString("N")[..6], "G",
            WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Sunday }),
            new[]
            {
                new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null),
                new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null),
                new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null)
            });
        await WithUnitOfWorkAsync(async () =>
        {
            await _shiftRepo.InsertAsync(shift);
            await _groupRepo.InsertAsync(group);
        });
        return group.Id;
    }

    [Fact]
    public async Task No_Rule_Boundary_In_The_Look_Back_Window_Writes_Nothing()
    {
        await GivenSharedEmployeeAsync();
        // 生效日早于回看窗口且从未对账：若 worker 越界对账全部规则，就会给 X 建出分配
        await RuleAsync(_dqa, Guid.NewGuid());
        var before = await _assignmentRepo.GetCountAsync();

        var outcome = await _worker.ReconcileTenantAsync(ServiceProvider, null);

        outcome.Changes.ShouldBeEmpty();
        (await _assignmentRepo.GetCountAsync()).ShouldBe(before);
    }

    /// <summary>X 先归检测中心的高优先级规则管到 01-12，DQA 的规则一直让位；另一条检测中心规则今天才生效，优先级为 <paramref name="takeoverPriority"/>。
    /// worker 停到今天才跑：01-13、01-14 仍归 DQA 管，今天起归新规则（优先级更高）或冲突（与 DQA 同档）。</summary>
    private async Task<(AssignmentRule Dqa, EmployeeAssignment Rival)> GivenRivalExpiredAndAnotherStartingTodayAsync(int takeoverPriority)
    {
        await GivenSharedEmployeeAsync();
        var dqaRule = await RuleAsync(_dqa, Guid.NewGuid());
        var highRule = await RuleAsync(_lab, Guid.NewGuid(), expiry: Today.AddDays(-3), priority: 1);
        await _expander.ExpandAsync(dqaRule, RuleStart.AddDays(4));
        await _expander.ExpandAsync(highRule, RuleStart.AddDays(4));
        var rival = (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldHaveSingleItem();
        rival.RuleId.ShouldBe(highRule.Id);
        await RuleAsync(_lab, Guid.NewGuid(), effective: Today, priority: takeoverPriority);
        return (dqaRule, rival);
    }

    [Fact]
    public async Task Missed_Days_Are_Backfilled_Up_To_Yesterday_When_A_Higher_Rule_Takes_Over_Today()
    {
        var (dqaRule, rival) = await GivenRivalExpiredAndAnotherStartingTodayAsync(takeoverPriority: 2);
        // 保存规则时的对账只看今天起：今天已归新规则，不替它补过去
        await _expander.ExpandAsync(dqaRule);
        (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldHaveSingleItem().Id.ShouldBe(rival.Id);

        await _worker.ReconcileTenantAsync(ServiceProvider, null);

        var assignments = await _assignmentRepo.GetListByEmployeeAsync(_x);
        assignments.Count.ShouldBe(3);
        assignments.Single(a => a.Id == rival.Id).ExpiryDate.ShouldBe(rival.ExpiryDate);
        var backfilled = assignments.Single(a => a.RuleId == dqaRule.Id);
        backfilled.EffectiveDate.ShouldBe(rival.ExpiryDate!.Value.AddDays(1));
        backfilled.ExpiryDate.ShouldBe(Yesterday);
        var takenOver = assignments.Single(a => a.Id != rival.Id && a.RuleId != dqaRule.Id);
        takenOver.EffectiveDate.ShouldBe(Today);
        takenOver.ExpiryDate.ShouldBeNull();

        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        (await _worker.ReconcileTenantAsync(ServiceProvider, null)).Changes.ShouldBeEmpty();
        capture.Captured.ShouldBeEmpty();
        (await _assignmentRepo.GetListByEmployeeAsync(_x)).Select(a => (a.Id, a.EffectiveDate, a.ExpiryDate))
            .ShouldBe(assignments.Select(a => (a.Id, a.EffectiveDate, a.ExpiryDate)), ignoreOrder: true);
    }

    /// <summary>冲突从规则生效起就一直在、今天仍在：今天的重叠分析把截止日算成今天，但回填区间里每一天也都冲突，一天都不该补。</summary>
    [Fact]
    public async Task A_Conflict_That_Started_Long_Before_Today_Is_Not_Backfilled()
    {
        await GivenSharedEmployeeAsync();
        await RuleAsync(_dqa, Guid.NewGuid());
        await RuleAsync(_lab, Guid.NewGuid());
        await GivenDatedRuleThatReachesXAsync();

        var outcome = await _worker.ReconcileTenantAsync(ServiceProvider, null);

        outcome.Changes.ShouldNotBeNull().ShouldNotContain(c => c.EmployeeId == _x);
        (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldBeEmpty();
    }

    /// <summary>更高优先级的规则一直管着 X（只是它名下的分配缺了）：低优先级规则在回填区间里每天都让位，不能替它补。</summary>
    [Fact]
    public async Task A_Rule_That_Has_Yielded_Since_Long_Before_Today_Does_Not_Backfill()
    {
        await GivenSharedEmployeeAsync();
        var dqaRule = await RuleAsync(_dqa, Guid.NewGuid());
        await RuleAsync(_lab, Guid.NewGuid(), priority: 1);
        await GivenDatedRuleThatReachesXAsync();

        await _worker.ReconcileTenantAsync(ServiceProvider, null);

        (await _assignmentRepo.GetListByEmployeeAsync(_x)).ShouldNotContain(a => a.RuleId == dqaRule.Id);
    }

    /// <summary>边界日落在回看窗口里、覆盖 X 却把他排除在外的标签规则：只为让 worker 把 X 拉进对账，本身不给他分配。</summary>
    private async Task GivenDatedRuleThatReachesXAsync()
    {
        var tag = new EmployeeTag(_guidGenerator.Create(), null, "窗口内");
        await _tagRepo.InsertAsync(tag, autoSave: true);
        await _tagMemberRepo.InsertAsync(EmployeeTagMember.ForEmployee(_guidGenerator.Create(), null, tag.Id, _x), autoSave: true);
        var rule = AssignmentRule.ForTag(_guidGenerator.Create(), null, Guid.NewGuid(), tag.Id, Today.AddDays(-2), null, priority: 0);
        rule.SetExcluded(new[] { _x });
        await _ruleRepo.InsertAsync(rule, autoSave: true);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class AssignmentRulePlanner_Tests
{
    private static readonly DateOnly Today = new(2026, 1, 15);
    private static readonly DateOnly RuleStart = new(2026, 1, 1);
    private static readonly Guid DepartmentId = new("dddddddd-0000-0000-0000-000000000001");
    private static readonly Guid TargetGroupId = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid OtherGroupId = new("22222222-0000-0000-0000-000000000002");

    private static AssignmentRule Rule(DateOnly? expiryDate = null, IEnumerable<Guid>? excluded = null, DateOnly? effectiveDate = null)
    {
        var rule = AssignmentRule.ForDepartment(Guid.NewGuid(), null, TargetGroupId, DepartmentId, false, effectiveDate ?? RuleStart, expiryDate, priority: 0);
        if (excluded != null) rule.SetExcluded(excluded);
        return rule;
    }

    private static Employee Employee(DateOnly? hireDate = null, DateOnly? leaveDate = null)
    {
        var employee = new Employee(Guid.NewGuid(), null, "合成员工");
        employee.SetDepartment(DepartmentId, "合成部门", Guid.NewGuid);
        employee.CorrectHireDate(hireDate);
        if (leaveDate is { } leave) employee.Terminate(leave);
        return employee;
    }

    private static EmployeeAssignment Assignment(Guid employeeId, Guid groupId, DateOnly effectiveDate, DateOnly? expiryDate = null, Guid? ruleId = null)
        => new(Guid.NewGuid(), null, employeeId, groupId, effectiveDate, expiryDate, AssignmentSource.DepartmentRule, ruleId);

    private static ExpansionPlan Plan(AssignmentRule rule, IReadOnlyList<Employee> employees,
        IReadOnlyList<EmployeeAssignment>? existing = null, IReadOnlyList<EmployeeAssignment>? others = null,
        Func<EmployeeAssignment, bool>? moreSpecific = null,
        IReadOnlyDictionary<Guid, MembershipCutoff>? cutoffs = null, IReadOnlyDictionary<Guid, DateOnly>? floors = null,
        IReadOnlyDictionary<Guid, BackfillSpan[]>? spans = null)
        => AssignmentRulePlanner.Plan(rule, Today, employees,
            existing ?? Array.Empty<EmployeeAssignment>(),
            (others ?? Array.Empty<EmployeeAssignment>()).ToLookup(a => a.EmployeeId),
            moreSpecific ?? (_ => false),
            id => cutoffs?.GetValueOrDefault(id),
            id => spans?.GetValueOrDefault(id)
                ?? (floors != null && floors.TryGetValue(id, out var day) && day < Today ? new[] { new BackfillSpan(day, Today.AddDays(-1)) } : Array.Empty<BackfillSpan>()));

    /// <summary>返聘的人回填空档要从规则生效日起，不是从返聘日起：返聘前那段任职也归这条规则管，空档里的日子由 IsActiveOn 排除。</summary>
    [Fact]
    public void Rehired_Member_Is_Backfilled_From_The_Rule_Start_Not_The_Rehire_Date()
    {
        var rehired = Employee(hireDate: new DateOnly(2025, 6, 1), leaveDate: new DateOnly(2026, 1, 5));
        rehired.Rehire(new DateOnly(2026, 1, 10));

        var plan = Plan(Rule(), new[] { rehired },
            spans: new Dictionary<Guid, BackfillSpan[]> { [rehired.Id] = new[] { new BackfillSpan(RuleStart, Today.AddDays(-1)) } });

        plan.Changes.Where(c => c.Kind == PlannedChangeKind.Create).Min(c => c.From).ShouldBe(RuleStart);
    }

    /// <summary>空档中间有几天归别的规则管：前面的空档单独成一段、止于它的最后一天；最后一段若连到昨天就与今天起的分配连成一条，否则今天起另建一条。</summary>
    [Fact]
    public void Separate_Backfill_Spans_Become_Separate_Assignments_And_Only_One_Reaching_Yesterday_Runs_On()
    {
        var newcomer = Employee(hireDate: Today.AddDays(-10));
        var spans = new[] { new BackfillSpan(Today.AddDays(-10), Today.AddDays(-6)), new BackfillSpan(Today.AddDays(-3), Today.AddDays(-1)) };

        Plan(Rule(), new[] { newcomer }, spans: new Dictionary<Guid, BackfillSpan[]> { [newcomer.Id] = spans })
            .Changes.Select(c => (c.Kind, c.From, c.To)).ShouldBe(new[]
            {
                (PlannedChangeKind.Create, Today.AddDays(-10), (DateOnly?)Today.AddDays(-6)),
                (PlannedChangeKind.Create, Today.AddDays(-3), (DateOnly?)null)
            });
        Plan(Rule(), new[] { newcomer }, spans: new Dictionary<Guid, BackfillSpan[]> { [newcomer.Id] = new[] { spans[0] } })
            .Changes.Select(c => (c.From, c.To)).ShouldBe(new[] { (Today.AddDays(-10), (DateOnly?)Today.AddDays(-6)), (Today, (DateOnly?)null) });
    }

    [Fact]
    public void A_New_Member_Starts_From_Their_Backfill_Floor_And_Everyone_Else_From_Today()
    {
        var newcomer = Employee(hireDate: new DateOnly(2026, 1, 5));
        var veteran = Employee(hireDate: new DateOnly(2026, 1, 5));

        var plan = Plan(Rule(), new[] { newcomer, veteran }, floors: new Dictionary<Guid, DateOnly> { [newcomer.Id] = new(2026, 1, 5) });

        plan.Created.ShouldBe(2);
        plan.Changes.ShouldAllBe(c => c.Kind == PlannedChangeKind.Create && c.Reason == ChangeReason.Joined && c.ToGroupId == TargetGroupId);
        plan.Changes.Single(c => c.EmployeeId == newcomer.Id).From.ShouldBe(new DateOnly(2026, 1, 5));
        plan.Changes.Single(c => c.EmployeeId == veteran.Id).From.ShouldBe(Today);
        plan.EarliestEffectiveDate.ShouldBe(new DateOnly(2026, 1, 5));
    }

    [Fact]
    public void A_Group_Change_Closes_A_Live_Assignment_But_Deletes_One_That_Has_Not_Started()
    {
        var live = Employee();
        var future = Employee();
        var existing = new[]
        {
            Assignment(live.Id, OtherGroupId, RuleStart),
            Assignment(future.Id, OtherGroupId, new DateOnly(2026, 6, 1))
        };

        var plan = Plan(Rule(), new[] { live, future }, existing);

        var closed = plan.Changes.Single(c => c.Kind == PlannedChangeKind.Close);
        closed.EmployeeId.ShouldBe(live.Id);
        closed.Reason.ShouldBe(ChangeReason.GroupChanged);
        closed.FromGroupId.ShouldBe(OtherGroupId);
        closed.To.ShouldBe(Today.AddDays(-1));
        plan.Changes.Single(c => c.Kind == PlannedChangeKind.Delete).EmployeeId.ShouldBe(future.Id);
        plan.Changes.Count(c => c.Kind == PlannedChangeKind.Create).ShouldBe(2);
        plan.Created.ShouldBe(2);
        plan.Updated.ShouldBe(0);
        plan.Closed.ShouldBe(1);   // 未生效的删除没有留下历史，不计入关闭数
    }

    [Fact]
    public void Excluded_Leavers_And_People_Who_Left_The_Department_Lose_The_Assignment_The_Rule_Gave_Them()
    {
        var excluded = Employee();
        var left = Employee(leaveDate: Today.AddDays(-1));
        var moved = Employee();
        var rule = Rule(excluded: new[] { excluded.Id });
        var existing = new[] { Assignment(excluded.Id, TargetGroupId, RuleStart), Assignment(left.Id, TargetGroupId, RuleStart), Assignment(moved.Id, TargetGroupId, RuleStart) };

        var plan = Plan(rule, new[] { excluded, left }, existing);

        plan.Changes.Count.ShouldBe(3);
        plan.Changes.ShouldAllBe(c => c.Kind == PlannedChangeKind.Close && c.To == Today.AddDays(-1));
        plan.Changes.Single(c => c.EmployeeId == excluded.Id).Reason.ShouldBe(ChangeReason.Excluded);
        plan.Changes.Single(c => c.EmployeeId == left.Id).Reason.ShouldBe(ChangeReason.Left);
        plan.Changes.Single(c => c.EmployeeId == moved.Id).Reason.ShouldBe(ChangeReason.NoLongerMember);
    }

    [Fact]
    public void An_Expired_Rule_Only_Pulls_Its_Assignments_Back_To_Yesterday_And_Grows_No_New_Ones()
    {
        var covered = Employee();
        var uncovered = Employee();
        var existing = new[] { Assignment(covered.Id, TargetGroupId, RuleStart) };

        var plan = Plan(Rule(expiryDate: new DateOnly(2026, 1, 10)), new[] { covered, uncovered }, existing);

        plan.Created.ShouldBe(0);
        var change = plan.Changes.ShouldHaveSingleItem();
        change.Kind.ShouldBe(PlannedChangeKind.UpdateExpiry);
        change.To.ShouldBe(Today.AddDays(-1));
    }

    [Fact]
    public void The_Rule_Yields_To_A_More_Specific_Rule_And_Replaces_A_Less_Specific_One()
    {
        var employee = Employee();
        var others = new[] { Assignment(employee.Id, OtherGroupId, RuleStart, ruleId: Guid.NewGuid()) };

        Plan(Rule(), new[] { employee }, others: others, moreSpecific: _ => true).Changes.ShouldBeEmpty();

        var plan = Plan(Rule(), new[] { employee }, others: others);
        plan.Changes.Single(c => c.Kind == PlannedChangeKind.Close).Reason.ShouldBe(ChangeReason.ReplacedByThisRule);
        plan.Changes.Single(c => c.Kind == PlannedChangeKind.Create).ToGroupId.ShouldBe(TargetGroupId);
    }

    [Fact]
    public void A_Longer_Rule_Expiry_Is_Carried_Onto_The_Existing_Assignment()
    {
        var employee = Employee();
        var existing = new[] { Assignment(employee.Id, TargetGroupId, RuleStart, new DateOnly(2026, 9, 30)) };

        var plan = Plan(Rule(expiryDate: new DateOnly(2026, 12, 31)), new[] { employee }, existing);

        var change = plan.Changes.ShouldHaveSingleItem();
        change.Kind.ShouldBe(PlannedChangeKind.UpdateExpiry);
        change.To.ShouldBe(new DateOnly(2026, 12, 31));
        plan.Updated.ShouldBe(1);
    }

    [Fact]
    public void A_Group_Change_Still_Applies_Before_A_Future_Conflict_Starts()
    {
        var live = Employee();
        var notStarted = Employee();
        var conflictFrom = Today.AddDays(10);
        var existing = new[]
        {
            Assignment(live.Id, OtherGroupId, RuleStart),
            Assignment(notStarted.Id, OtherGroupId, Today.AddDays(3))
        };
        var cutoffs = new Dictionary<Guid, MembershipCutoff>
        {
            [live.Id] = new(conflictFrom, IsConflict: true),
            [notStarted.Id] = new(conflictFrom, IsConflict: true)
        };

        var plan = Plan(Rule(), new[] { live, notStarted }, existing, cutoffs: cutoffs);

        var closed = plan.Changes.Single(c => c.Kind == PlannedChangeKind.Close);
        closed.EmployeeId.ShouldBe(live.Id);
        closed.Reason.ShouldBe(ChangeReason.GroupChanged);
        closed.To.ShouldBe(Today.AddDays(-1));
        var deleted = plan.Changes.Single(c => c.Kind == PlannedChangeKind.Delete);
        deleted.EmployeeId.ShouldBe(notStarted.Id);
        deleted.Reason.ShouldBe(ChangeReason.GroupChanged);
        var created = plan.Changes.Where(c => c.Kind == PlannedChangeKind.Create).ToList();
        created.Count.ShouldBe(2);
        created.ShouldAllBe(c => c.ToGroupId == TargetGroupId && c.From == Today && c.To == conflictFrom.AddDays(-1));
    }

    [Fact]
    public void An_Assignment_Held_Into_A_Started_Conflict_Or_Already_In_The_Rules_Group_Is_Left_Alone()
    {
        var holder = Employee();
        Plan(Rule(), new[] { holder }, new[] { Assignment(holder.Id, OtherGroupId, RuleStart) },
            cutoffs: new Dictionary<Guid, MembershipCutoff> { [holder.Id] = new(Today, IsConflict: true) }).Changes.ShouldBeEmpty();
        Plan(Rule(), new[] { holder }, new[] { Assignment(holder.Id, TargetGroupId, RuleStart) },
            cutoffs: new Dictionary<Guid, MembershipCutoff> { [holder.Id] = new(Today.AddDays(10), IsConflict: true) }).Changes.ShouldBeEmpty();
    }

    /// <summary>回填从下界起，但不早于入职日、不早于规则生效日；下界已到今天的人照旧从今天起。</summary>
    [Fact]
    public void A_Backfill_Starts_From_The_Floor_But_Not_Before_The_Hire_Date_Or_The_Rule_Start()
    {
        var free = Employee();
        var hiredInTheGap = Employee(hireDate: Today.AddDays(-2));
        var blockedUntilYesterday = Employee();
        var floors = new Dictionary<Guid, DateOnly>
        {
            [free.Id] = Today.AddDays(-6),
            [hiredInTheGap.Id] = Today.AddDays(-6),
            [blockedUntilYesterday.Id] = Today
        };

        var plan = Plan(Rule(), new[] { free, hiredInTheGap, blockedUntilYesterday }, floors: floors);

        DateOnly StartOf(Employee e) => plan.Changes.Single(c => c.EmployeeId == e.Id && c.Kind == PlannedChangeKind.Create).From;
        StartOf(free).ShouldBe(Today.AddDays(-6));
        StartOf(hiredInTheGap).ShouldBe(Today.AddDays(-2));
        StartOf(blockedUntilYesterday).ShouldBe(Today);

        var ruleStart = Today.AddDays(-3);
        Plan(Rule(effectiveDate: ruleStart), new[] { free }, floors: floors).Changes.ShouldHaveSingleItem().From.ShouldBe(ruleStart);
    }

    /// <summary>今天起让位或冲突的人，下界之后漏掉的日子仍归本规则：补到昨天为止。新人与老员工同一口径；没有下界、或下界已到今天的人不动。</summary>
    [Fact]
    public void Someone_Cut_Off_Today_Is_Backfilled_Up_To_Yesterday_From_Their_Floor()
    {
        var yielded = Employee();
        var conflicted = Employee();
        var newcomer = Employee(hireDate: RuleStart);
        var covered = Employee();
        var withoutFloor = Employee();
        var employees = new[] { yielded, conflicted, newcomer, covered, withoutFloor };
        var cutoffs = employees.ToDictionary(e => e.Id, e => new MembershipCutoff(Today, e == conflicted));
        var floors = new Dictionary<Guid, DateOnly>
        {
            [yielded.Id] = Today.AddDays(-3),
            [conflicted.Id] = Today.AddDays(-6),
            [newcomer.Id] = RuleStart,
            [covered.Id] = Today
        };

        var plan = Plan(Rule(), employees, cutoffs: cutoffs, floors: floors);

        plan.Changes.Count.ShouldBe(3);
        plan.Changes.ShouldAllBe(c => c.Kind == PlannedChangeKind.Create && c.To == Today.AddDays(-1));
        plan.Changes.Single(c => c.EmployeeId == yielded.Id).From.ShouldBe(Today.AddDays(-3));
        plan.Changes.Single(c => c.EmployeeId == conflicted.Id).From.ShouldBe(Today.AddDays(-6));
        plan.Changes.Single(c => c.EmployeeId == newcomer.Id).From.ShouldBe(RuleStart);
    }
}

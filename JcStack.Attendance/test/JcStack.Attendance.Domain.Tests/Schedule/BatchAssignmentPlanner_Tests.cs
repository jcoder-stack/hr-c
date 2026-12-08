using System;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class BatchAssignmentPlanner_Tests
{
    private static readonly DateOnly Effective = new(2026, 3, 1);
    private static readonly Guid TargetGroupId = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid OtherGroupId = new("22222222-0000-0000-0000-000000000002");

    private static EmployeeAssignment Assignment(Guid employeeId, AssignmentSource source, DateOnly effectiveDate, DateOnly? expiryDate = null, Guid? ruleId = null, DateOnly? anchorDate = null)
        => new(Guid.NewGuid(), null, employeeId, OtherGroupId, effectiveDate, expiryDate, source, ruleId, anchorDate);

    private static BatchAssignmentPlan Plan(IReadOnlyList<Guid> employeeIds, bool closeExistingManual = true,
        IEnumerable<EmployeeAssignment>? overlapping = null, DateOnly? expiry = null)
    {
        var rows = (overlapping ?? Array.Empty<EmployeeAssignment>()).ToList();
        return BatchAssignmentPlanner.Plan(employeeIds, TargetGroupId, Effective, expiry, closeExistingManual,
            rows.Where(a => a.Source == AssignmentSource.Manual).ToLookup(a => a.EmployeeId),
            rows.Where(a => a.Source == AssignmentSource.DepartmentRule).ToLookup(a => a.EmployeeId));
    }

    [Fact]
    public void An_Overlapping_Manual_Assignment_Is_Truncated_When_It_Started_Earlier_And_Deleted_Otherwise()
    {
        var truncated = Guid.NewGuid();
        var deleted = Guid.NewGuid();
        var running = Assignment(truncated, AssignmentSource.Manual, Effective.AddDays(-30), Effective.AddDays(19));
        // 同一人在新区间里还有一段更晚的单日分配：它不覆盖起始日，同样要收掉
        var laterOneDay = Assignment(truncated, AssignmentSource.Manual, Effective.AddDays(20), Effective.AddDays(20));
        var upcoming = Assignment(deleted, AssignmentSource.Manual, Effective);

        var plan = Plan(new[] { truncated, deleted }, overlapping: new[] { running, laterOneDay, upcoming });

        plan.Create.ShouldBe(new[] { truncated, deleted });
        var truncation = plan.TruncateManual.ShouldHaveSingleItem();
        truncation.Assignment.ShouldBeSameAs(running);
        // 尾部收窄到新区间前一天，前面那段历史留着
        truncation.NewExpiry.ShouldBe(Effective.AddDays(-1));
        plan.DeleteManual.ShouldBe(new[] { laterOneDay, upcoming });
    }

    [Fact]
    public void Nobody_Is_Assigned_When_Overlaps_Are_Not_Allowed_To_Be_Closed()
    {
        var blocked = Guid.NewGuid();
        var clean = Guid.NewGuid();

        var plan = Plan(new[] { blocked, clean }, closeExistingManual: false,
            overlapping: new[] { Assignment(blocked, AssignmentSource.Manual, Effective.AddDays(-30)) });

        // 一个人重叠就整批不做：部分写入、部分拒绝会留下谁进了新组说不清的中间状态
        plan.Rejected.ShouldBe(new[] { blocked });
        plan.Create.ShouldBeEmpty();
        plan.TruncateManual.ShouldBeEmpty();
        plan.DeleteManual.ShouldBeEmpty();
    }

    [Fact]
    public void An_Overlapping_Rule_Assignment_Is_Reported_As_Overridden_And_Left_Alone()
    {
        var employeeId = Guid.NewGuid();
        var byRule = Assignment(employeeId, AssignmentSource.DepartmentRule, Effective.AddDays(-30), ruleId: Guid.NewGuid());

        var plan = Plan(new[] { employeeId }, overlapping: new[] { byRule });

        plan.OverrideRule.ShouldHaveSingleItem().ShouldBeSameAs(byRule);
        plan.Create.ShouldBe(new[] { employeeId });
        plan.TruncateManual.ShouldBeEmpty();
        plan.DeleteManual.ShouldBeEmpty();
    }

    [Fact]
    public void A_Manual_Assignment_Reaching_Past_A_Bounded_Range_Keeps_Its_Tail()
    {
        var employeeId = Guid.NewGuid();
        var end = Effective.AddDays(9);
        var reachingPast = Assignment(employeeId, AssignmentSource.Manual, Effective.AddDays(5), end.AddDays(30));
        var inside = Assignment(employeeId, AssignmentSource.Manual, Effective, Effective.AddDays(4));

        var plan = Plan(new[] { employeeId }, overlapping: new[] { inside, reachingPast }, expiry: end);

        plan.DeleteManual.ShouldHaveSingleItem().ShouldBeSameAs(inside);
        var postponement = plan.PostponeManual.ShouldHaveSingleItem();
        postponement.Assignment.ShouldBeSameAs(reachingPast);
        postponement.NewEffective.ShouldBe(end.AddDays(1));
        plan.TruncateManual.ShouldBeEmpty();
    }

    [Fact]
    public void An_Open_Ended_Manual_Assignment_Starting_Inside_A_Bounded_Range_Is_Postponed_Rather_Than_Deleted()
    {
        var employeeId = Guid.NewGuid();
        var end = Effective.AddDays(9);
        var openEnded = Assignment(employeeId, AssignmentSource.Manual, end);

        var plan = Plan(new[] { employeeId }, overlapping: new[] { openEnded }, expiry: end);

        plan.PostponeManual.ShouldHaveSingleItem().NewEffective.ShouldBe(end.AddDays(1));
        plan.DeleteManual.ShouldBeEmpty();
    }

    [Fact]
    public void A_Manual_Assignment_Spanning_The_Whole_Range_Is_Split_Around_It()
    {
        var employeeId = Guid.NewGuid();
        var anchor = new DateOnly(2026, 1, 5);
        var spanning = Assignment(employeeId, AssignmentSource.Manual, Effective.AddDays(-31), anchorDate: anchor);

        var plan = Plan(new[] { employeeId }, overlapping: new[] { spanning }, expiry: Effective);

        plan.TruncateManual.ShouldHaveSingleItem().NewExpiry.ShouldBe(Effective.AddDays(-1));
        var split = plan.SplitManual.ShouldHaveSingleItem();
        split.Original.ShouldBeSameAs(spanning);
        // 新区间之后那段还归原来的组、原来的相位，失效日也不变
        split.EffectiveDate.ShouldBe(Effective.AddDays(1));
        split.ExpiryDate.ShouldBeNull();
        plan.PostponeManual.ShouldBeEmpty();
        plan.DeleteManual.ShouldBeEmpty();
    }

    [Fact]
    public void The_Overridden_Rule_Assignments_Are_Counted_Once_Per_Person()
    {
        var twice = Guid.NewGuid();
        var once = Guid.NewGuid();
        var rows = new[]
        {
            Assignment(twice, AssignmentSource.DepartmentRule, Effective.AddDays(-30), Effective.AddDays(3), Guid.NewGuid()),
            Assignment(twice, AssignmentSource.DepartmentRule, Effective.AddDays(4), ruleId: Guid.NewGuid()),
            Assignment(once, AssignmentSource.DepartmentRule, Effective, ruleId: Guid.NewGuid())
        };

        var plan = Plan(new[] { twice, once }, overlapping: rows);

        plan.OverrideRule.Count.ShouldBe(3);
        plan.OverrideRuleEmployeeCount.ShouldBe(2);
    }

    [Fact]
    public void A_Manual_Assignment_Ending_Exactly_On_The_Range_End_Leaves_Nothing_To_Keep_After_It()
    {
        var employeeId = Guid.NewGuid();
        var end = Effective.AddDays(9);
        var fromBefore = Assignment(employeeId, AssignmentSource.Manual, Effective.AddDays(-10), end);
        var fromInside = Assignment(Guid.NewGuid(), AssignmentSource.Manual, Effective, end);

        var plan = Plan(new[] { employeeId, fromInside.EmployeeId }, overlapping: new[] { fromBefore, fromInside }, expiry: end);

        plan.TruncateManual.ShouldHaveSingleItem().Assignment.ShouldBeSameAs(fromBefore);
        plan.DeleteManual.ShouldHaveSingleItem().ShouldBeSameAs(fromInside);
        plan.SplitManual.ShouldBeEmpty();
        plan.PostponeManual.ShouldBeEmpty();
    }
}

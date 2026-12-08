using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class RosterAssignmentPlanner_Tests
{
    private static readonly Guid G2 = Guid.NewGuid();
    private static readonly Guid Big = Guid.NewGuid();
    private static readonly DateOnly Hired = new(2025, 1, 1);
    private static DateOnly D(int m, int d) => new(2026, m, d);

    [Fact]
    public void A_First_Month_Opens_A_Segment_From_The_Month_Start_Bounded_By_Hire_And_Leave()
    {
        RosterAssignmentPlanner.Apply(Array.Empty<AssignmentSegment>(), D(6, 1), G2, Hired, null, laterMonthsImported: false)
            .ShouldHaveSingleItem().ShouldBe(new AssignmentSegment(null, G2, D(6, 1), null));
        RosterAssignmentPlanner.Apply(Array.Empty<AssignmentSegment>(), D(8, 1), G2, D(8, 10), D(8, 20), laterMonthsImported: false)
            .ShouldHaveSingleItem().ShouldBe(new AssignmentSegment(null, G2, D(8, 10), D(8, 20)));
        RosterAssignmentPlanner.Apply(Array.Empty<AssignmentSegment>(), D(8, 1), G2, Hired, D(7, 31), laterMonthsImported: false).ShouldBeEmpty();
    }

    [Fact]
    public void Same_Group_Next_Month_Changes_Nothing()
    {
        var id = Guid.NewGuid();
        var existing = new[] { new AssignmentSegment(id, G2, D(6, 1), null) };

        var desired = RosterAssignmentPlanner.Apply(existing, D(7, 1), G2, Hired, null, laterMonthsImported: false);

        AssignmentSegments.Diff(existing, desired).ShouldBeEmpty();
    }

    [Fact]
    public void Group_Change_Closes_The_Old_Segment_At_Previous_Month_End_Without_Bringing_It_Back()
    {
        var id = Guid.NewGuid();
        var existing = new[] { new AssignmentSegment(id, G2, D(6, 1), null) };

        var desired = RosterAssignmentPlanner.Apply(existing, D(7, 1), Big, Hired, null, laterMonthsImported: false);

        desired.ShouldBe(new[] { new AssignmentSegment(id, G2, D(6, 1), D(6, 30)), new AssignmentSegment(null, Big, D(7, 1), null) });
        var changes = AssignmentSegments.Diff(existing, desired);
        changes.ShouldContain(new AssignmentSegmentChange(AssignmentChangeKind.Update, id, G2, D(6, 1), D(6, 30)));
        changes.ShouldContain(new AssignmentSegmentChange(AssignmentChangeKind.Create, null, Big, D(7, 1), null));
        changes.Count.ShouldBe(2);
    }

    [Fact]
    public void Earlier_Month_Inserted_Before_Existing_Open_Segment()
    {
        var id = Guid.NewGuid();
        var existing = new[] { new AssignmentSegment(id, Big, D(8, 1), null) };

        var desired = RosterAssignmentPlanner.Apply(existing, D(6, 1), G2, Hired, null, laterMonthsImported: true);

        desired.ShouldBe(new[] { new AssignmentSegment(null, G2, D(6, 1), D(6, 30)), new AssignmentSegment(id, Big, D(8, 1), null) });
    }

    [Fact]
    public void Earlier_Month_With_The_Same_Group_Merges_Into_The_Following_Segment()
    {
        var id = Guid.NewGuid();
        var existing = new[] { new AssignmentSegment(id, G2, D(7, 1), null) };

        var changes = AssignmentSegments.Diff(existing, RosterAssignmentPlanner.Apply(existing, D(6, 1), G2, Hired, null, laterMonthsImported: true));

        changes.ShouldHaveSingleItem().ShouldBe(new AssignmentSegmentChange(AssignmentChangeKind.Update, id, G2, D(6, 1), null));
    }

    [Fact]
    public void Reimporting_A_Middle_Month_With_Another_Group_Splits_The_Segment()
    {
        var id = Guid.NewGuid();
        var existing = new[] { new AssignmentSegment(id, G2, D(6, 1), null) };

        var desired = RosterAssignmentPlanner.Apply(existing, D(7, 1), Big, Hired, null, laterMonthsImported: true);

        desired.ShouldBe(new[]
        {
            new AssignmentSegment(id, G2, D(6, 1), D(6, 30)),
            new AssignmentSegment(null, Big, D(7, 1), D(7, 31)),
            new AssignmentSegment(null, G2, D(8, 1), null)
        });
    }

    [Fact]
    public void Unknown_Group_Removes_Coverage_For_The_Month_Only()
    {
        var id = Guid.NewGuid();
        var existing = new[] { new AssignmentSegment(id, G2, D(6, 1), D(7, 31)) };

        var desired = RosterAssignmentPlanner.Apply(existing, D(7, 1), null, Hired, null, laterMonthsImported: false);

        desired.ShouldHaveSingleItem().ShouldBe(new AssignmentSegment(id, G2, D(6, 1), D(6, 30)));
    }

    [Fact]
    public void A_Segment_Entirely_Inside_The_Month_Is_Deleted_When_Replaced()
    {
        var id = Guid.NewGuid();
        var existing = new[] { new AssignmentSegment(id, G2, D(7, 1), D(7, 31)) };

        var changes = AssignmentSegments.Diff(existing, RosterAssignmentPlanner.Apply(existing, D(7, 1), Big, Hired, null, laterMonthsImported: false));

        changes.ShouldContain(new AssignmentSegmentChange(AssignmentChangeKind.Delete, id, G2, D(7, 1), D(7, 31)));
        changes.ShouldContain(c => c.Kind == AssignmentChangeKind.Create && c.GroupId == Big && c.From == D(7, 1) && c.To == null);
    }
}

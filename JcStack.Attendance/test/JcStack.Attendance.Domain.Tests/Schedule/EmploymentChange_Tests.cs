using System;
using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class EmploymentChange_Tests
{
    private static readonly DateOnly Today = new(2026, 10, 3);
    private static readonly Guid Emp = Guid.NewGuid();
    private static EmploymentSpan S(DateOnly? h, DateOnly? l) => new(h, l);

    [Fact]
    public void Leaving_And_Coming_Back_Starts_At_The_Gap_Not_At_The_First_Hire()
        => EmploymentChangeRescheduler.EarliestAffected(new EmploymentChange(Emp,
                new[] { S(new DateOnly(2024, 1, 1), null) },
                new[] { S(new DateOnly(2024, 1, 1), new DateOnly(2026, 9, 5)), S(new DateOnly(2026, 9, 15), null) }), Today)
            .ShouldBe(new DateOnly(2026, 9, 6));

    [Fact]
    public void Unchanged_Coverage_Needs_No_Rescheduling()
        => EmploymentChangeRescheduler.EarliestAffected(new EmploymentChange(Emp,
                new[] { S(new DateOnly(2024, 1, 1), null) }, new[] { S(new DateOnly(2024, 1, 1), null) }), Today)
            .ShouldBeNull();

    [Fact]
    public void A_Future_Only_Change_Starts_Today()
        => EmploymentChangeRescheduler.EarliestAffected(new EmploymentChange(Emp,
                new[] { S(new DateOnly(2024, 1, 1), null) }, new[] { S(new DateOnly(2024, 1, 1), new DateOnly(2026, 11, 30)) }), Today)
            .ShouldBe(Today);

    [Fact]
    public void Capture_Snapshots_Before_And_After()
    {
        var e = new Employee(Emp, null, "甲").CorrectHireDate(new DateOnly(2024, 1, 1));
        var change = EmploymentChange.Capture(e, x => x.Terminate(new DateOnly(2026, 9, 5)));
        change.Before.ShouldHaveSingleItem().LeaveDate.ShouldBeNull();
        change.After.ShouldHaveSingleItem().LeaveDate.ShouldBe(new DateOnly(2026, 9, 5));
    }
}

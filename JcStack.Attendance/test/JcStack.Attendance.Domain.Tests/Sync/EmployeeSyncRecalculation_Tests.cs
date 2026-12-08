using System;
using System.Collections.Generic;
using JcStack.Attendance.Periods;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class EmployeeSyncRecalculation_Tests
{
    private static DateOnly D(int month, int day) => new(2026, month, day);
    private static ClosedRange Closed(DateOnly from, DateOnly to) => new(from, to, "closed");
    private static readonly DateOnly Today = D(12, 31);

    private static EmployeeRecalculationPlan Plan(DateOnly from, DateOnly to, IReadOnlyCollection<(DateOnly, DateOnly)> changed, params ClosedRange[] closed)
        => EmployeeSyncRecalculation.PlanRange(from, to, changed, Today, closed, 62);

    [Fact]
    public void Changes_inside_the_period_leave_the_range_alone()
    {
        var plan = Plan(D(11, 1), D(11, 30), new[] { (D(11, 3), D(11, 5)) });

        (plan.From, plan.To).ShouldBe((D(11, 1), D(11, 30)));
        plan.NotCovered.ShouldBeEmpty();
    }

    [Fact]
    public void A_change_spilling_into_an_open_neighbour_period_extends_the_range_on_that_side()
    {
        var plan = Plan(D(11, 1), D(11, 30), new[] { (D(10, 30), D(11, 2)), (D(11, 29), D(12, 2)) });

        (plan.From, plan.To).ShouldBe((D(10, 30), D(12, 2)));
        plan.NotCovered.ShouldBeEmpty();
    }

    [Fact]
    public void Closed_days_are_trimmed_from_the_extension()
    {
        var plan = Plan(D(11, 1), D(11, 30), new[] { (D(10, 20), D(11, 2)) }, Closed(D(10, 1), D(10, 25)));

        (plan.From, plan.To).ShouldBe((D(10, 26), D(11, 30)));
        plan.NotCovered.ShouldBeEmpty();
    }

    [Fact]
    public void A_neighbour_that_is_wholly_closed_adds_nothing()
    {
        var plan = Plan(D(11, 1), D(11, 30), new[] { (D(10, 30), D(11, 2)) }, Closed(D(10, 1), D(10, 31)));

        (plan.From, plan.To).ShouldBe((D(11, 1), D(11, 30)));
        plan.NotCovered.ShouldBeEmpty();
    }

    [Fact]
    public void The_extension_does_not_run_past_today()
    {
        var plan = EmployeeSyncRecalculation.PlanRange(D(11, 1), D(11, 30), new[] { (D(11, 29), D(12, 20)) }, D(12, 5), new List<ClosedRange>(), 62);

        (plan.From, plan.To).ShouldBe((D(11, 1), D(12, 5)));
    }

    [Fact]
    public void Over_the_limit_falls_back_to_the_period_and_reports_the_days_left_out()
    {
        var plan = EmployeeSyncRecalculation.PlanRange(D(11, 1), D(11, 30), new[] { (D(9, 1), D(11, 2)), (D(11, 29), D(12, 2)) }, Today, new List<ClosedRange>(), 62);

        (plan.From, plan.To).ShouldBe((D(11, 1), D(11, 30)));
        plan.NotCovered.ShouldBe(new[] { (D(9, 1), D(10, 31)), (D(12, 1), D(12, 2)) });
    }

    [Fact]
    public void Pending_only_when_the_synced_data_is_newer_than_every_calculated_day()
    {
        var calculated = new DateTime(2026, 11, 5, 10, 0, 0, DateTimeKind.Utc);

        EmployeeSyncRecalculation.IsPending(calculated.AddMinutes(1), calculated).ShouldBeTrue();
        EmployeeSyncRecalculation.IsPending(calculated.AddMinutes(-1), calculated).ShouldBeFalse();
        EmployeeSyncRecalculation.IsPending(null, calculated).ShouldBeFalse();
        // 人工核算员工没有日行：没有「待重算」可言
        EmployeeSyncRecalculation.IsPending(calculated, null).ShouldBeFalse();
    }
}

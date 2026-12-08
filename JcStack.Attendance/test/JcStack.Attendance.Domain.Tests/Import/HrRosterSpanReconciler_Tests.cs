using System;
using System.Linq;
using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class HrRosterSpanReconciler_Tests
{
    private static readonly DateOnly Sep = new(2026, 9, 1);
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static EmploymentSpan S(DateOnly? h, DateOnly? l) => new(h, l);

    [Theory]
    [InlineData("2020-01-01", "2023-05-31", "2026-09-10", RosterSpanMatch.Rehire)]       // 情况 4，离职多久都算
    [InlineData("2024-01-01", "2026-09-05", "2026-09-15", RosterSpanMatch.Rehire)]       // 本月先离职、月内又回来
    [InlineData("2024-01-01", null, "2024-02-01", RosterSpanMatch.SameSpan)]             // 情况 2：在职的人入职日期不同也是同一段
    [InlineData("2024-01-01", "2026-09-20", "2024-01-01", RosterSpanMatch.SameSpan)]     // 离职日在本月及以后仍算在职
    [InlineData("2024-01-01", "2026-07-31", "2025-06-01", RosterSpanMatch.Conflict)]     // 情况 6
    public void Decide_Matches_The_First_Roster_Span_Against_A_Single_System_Span(string hire, string? leave, string rosterHire, RosterSpanMatch expected)
        => HrRosterSpanReconciler.Decide(new[] { S(DateOnly.Parse(hire), leave == null ? null : DateOnly.Parse(leave)) }, new RosterSpan(DateOnly.Parse(rosterHire), null), Sep)
            .ShouldBe(new RosterSpanDecision(expected));

    [Fact]
    public void Hire_Date_Inside_The_Previous_Span_Keeps_The_Rehire_Date()
        => HrRosterSpanReconciler.Decide(new[] { S(D(2024, 1, 1), D(2026, 3, 31)), S(D(2026, 8, 1), null) }, new RosterSpan(D(2024, 1, 1), null), Sep)
            .ShouldBe(new RosterSpanDecision(RosterSpanMatch.SameSpan, KeepSystemHireDate: true));

    [Fact]
    public void Kept_Rehire_Date_After_The_Roster_Leave_Date_Is_A_Conflict()
        => HrRosterSpanReconciler.Decide(new[] { S(D(2024, 1, 1), D(2026, 3, 31)), S(D(2026, 9, 15), null) }, new RosterSpan(D(2024, 1, 1), D(2026, 9, 10)), Sep)
            .Match.ShouldBe(RosterSpanMatch.Conflict);

    [Fact]
    public void Spans_Already_Recorded_Before_The_Current_One_Are_Skipped()   // 同一份「离职 + 返聘」花名册导第二次
        => HrRosterSpanReconciler.Unrecorded(new[] { S(D(2024, 1, 1), D(2026, 9, 5)), S(D(2026, 9, 15), null) },
                new[] { new RosterSpan(D(2024, 1, 1), D(2026, 9, 5)), new RosterSpan(D(2026, 9, 15), null) })
            .ShouldBe(new[] { new RosterSpan(D(2026, 9, 15), null) });

    [Fact]
    public void A_Span_Matching_The_Current_One_Is_Not_Skipped()   // 第一次导：系统只有一段在职，花名册要把它结束
        => HrRosterSpanReconciler.Unrecorded(new[] { S(D(2024, 1, 1), null) },
                new[] { new RosterSpan(D(2024, 1, 1), D(2026, 9, 5)), new RosterSpan(D(2026, 9, 15), null) })
            .Count.ShouldBe(2);

    [Fact]
    public void The_Last_Roster_Span_Is_Kept_Even_When_It_Matches_An_Earlier_System_Span()   // 花名册沿用原入职日期、没登记返聘
        => HrRosterSpanReconciler.Unrecorded(new[] { S(D(2024, 1, 1), D(2026, 3, 31)), S(D(2026, 8, 1), null) },
                new[] { new RosterSpan(D(2024, 1, 1), null) })
            .ShouldBe(new[] { new RosterSpan(D(2024, 1, 1), null) });

    [Theory]
    [InlineData(null)]
    [InlineData(25)]
    public void Same_Hire_Date_After_An_Earlier_Leave_Reopens_Or_Corrects_The_Leave_Date(int? rosterLeaveDay)   // 情况 5
    {
        var e = new Employee(Guid.NewGuid(), null, "甲").CorrectHireDate(D(2024, 1, 1)).Terminate(D(2026, 7, 20));
        var roster = new RosterSpan(D(2024, 1, 1), rosterLeaveDay is { } day ? D(2026, 7, day) : null);

        var decision = HrRosterSpanReconciler.Decide(e.Employments, roster, Sep);
        HrRosterSpanReconciler.Apply(e, decision, new[] { roster });

        decision.Match.ShouldBe(RosterSpanMatch.SameSpanAfterLeave);
        e.Employments.ShouldHaveSingleItem().LeaveDate.ShouldBe(roster.LeaveDate);
        e.Status.ShouldBe(rosterLeaveDay == null ? EmployeeStatus.Active : EmployeeStatus.Left);
    }

    [Fact]
    public void Apply_Closes_And_Reopens_For_Leave_And_Rehire_In_One_Month()   // 情况 8 落到在职员工
    {
        var e = new Employee(Guid.NewGuid(), null, "甲").CorrectHireDate(D(2024, 1, 1));
        var spans = new[] { new RosterSpan(D(2024, 1, 1), D(2026, 9, 5)), new RosterSpan(D(2026, 9, 15), null) };
        HrRosterSpanReconciler.Apply(e, HrRosterSpanReconciler.Decide(e.Employments, spans[0], Sep), spans);
        e.Employments.Select(s => (s.HireDate, s.LeaveDate)).ShouldBe(new (DateOnly?, DateOnly?)[] { (D(2024, 1, 1), D(2026, 9, 5)), (D(2026, 9, 15), null) });
        e.Status.ShouldBe(EmployeeStatus.Active);
    }

    [Fact]
    public void Apply_Keeps_The_Rehire_Date_When_Asked()
    {
        var e = new Employee(Guid.NewGuid(), null, "甲").CorrectHireDate(D(2024, 1, 1)).Terminate(D(2026, 3, 31)).Rehire(D(2026, 8, 1));
        HrRosterSpanReconciler.Apply(e, new RosterSpanDecision(RosterSpanMatch.SameSpan, KeepSystemHireDate: true), new[] { new RosterSpan(D(2024, 1, 1), null) });
        e.HireDate.ShouldBe(D(2026, 8, 1));
    }

    private static Employee Inferred(DateOnly? hire = null) => new Employee(Guid.NewGuid(), null, "甲").CorrectHireDate(hire ?? D(2024, 1, 1)).TerminateByWeCom(D(2026, 9, 10), D(2026, 9, 12));

    [Theory]
    [InlineData(9, "2024-01-01", null, "2026-09-10", true)]              // 同月仍列在职：保留推断
    [InlineData(10, "2024-01-01", null, null, false)]                    // 之后的月份仍列在职：撤销
    [InlineData(9, "2024-01-01", "2026-09-08", "2026-09-08", false)]     // 花名册日期覆盖
    [InlineData(10, "2024-02-01", "2026-10-03", "2026-10-03", false)]    // 入职日期不同也不算矛盾
    public void An_inferred_leave_gives_way_to_the_roster(int month, string hire, string? rosterLeave, string? expectedLeave, bool stillInferred)
    {
        var e = Inferred();
        var row = new RosterSpan(DateOnly.Parse(hire), rosterLeave == null ? null : DateOnly.Parse(rosterLeave));

        HrRosterSpanReconciler.Apply(e, HrRosterSpanReconciler.Decide(e, row, D(2026, month, 1)), new[] { row });

        e.Employments.ShouldHaveSingleItem().LeaveDate.ShouldBe(expectedLeave == null ? null : DateOnly.Parse(expectedLeave));
        e.IsLeaveInferred.ShouldBe(stillInferred);
    }

    [Fact]
    public void Roster_hire_date_after_an_inferred_leave_is_a_rehire()
    {
        var e = Inferred();
        var row = new RosterSpan(D(2026, 10, 8), null);

        HrRosterSpanReconciler.Apply(e, HrRosterSpanReconciler.Decide(e, row, D(2026, 10, 1)), new[] { row });

        e.Employments.ShouldBe(new[] { S(D(2024, 1, 1), D(2026, 9, 10)), S(D(2026, 10, 8), null) });
        e.IsLeaveInferred.ShouldBeFalse();
    }

    [Fact]
    public void Older_month_leave_date_replaces_an_inferred_one()
    {
        var e = Inferred();

        HrRosterSpanReconciler.ApplyOlderMonth(e, HrRosterSpanReconciler.PlanOlderMonth(e, new[] { new RosterSpan(D(2024, 1, 1), D(2026, 8, 20)) }, onLatestRoster: false, D(2026, 8, 1)));

        e.LeaveDate.ShouldBe(D(2026, 8, 20));
        e.IsLeaveInferred.ShouldBeFalse();
    }

    [Fact]
    public void Older_Month_Adds_A_Disjoint_Earlier_Span()
    {
        var plan = HrRosterSpanReconciler.PlanOlderMonth(new[] { S(D(2026, 8, 1), null) }, new[] { new RosterSpan(D(2025, 1, 1), D(2026, 6, 20)) },
            onLatestRoster: true, monthStart: new DateOnly(2026, 6, 1));
        plan.EarlierSpans.ShouldBe(new[] { new RosterSpan(D(2025, 1, 1), D(2026, 6, 20)) });
        plan.UncoveredDays.ShouldBeEmpty();
    }

    [Fact]
    public void Older_Month_Fills_A_Leave_Date_Only_For_Someone_Not_On_The_Latest_Roster()
    {
        var system = new[] { S(D(2024, 1, 1), null) };
        var roster = new[] { new RosterSpan(D(2024, 1, 1), D(2026, 6, 20)) };
        HrRosterSpanReconciler.PlanOlderMonth(system, roster, onLatestRoster: false, new DateOnly(2026, 6, 1)).FillLeaveDate.ShouldBe(D(2026, 6, 20));
        HrRosterSpanReconciler.PlanOlderMonth(system, roster, onLatestRoster: true, new DateOnly(2026, 6, 1)).FillLeaveDate.ShouldBeNull();
    }

    [Fact]
    public void Older_Month_Reports_Days_The_Roster_Calls_Employed_But_The_System_Does_Not()
    {
        var plan = HrRosterSpanReconciler.PlanOlderMonth(new[] { S(null, D(2026, 6, 10)) }, new[] { new RosterSpan(D(2026, 6, 15), null) },
            onLatestRoster: false, monthStart: new DateOnly(2026, 6, 1));
        plan.FillHireDate.ShouldBeNull();
        plan.UncoveredDays.First().ShouldBe(D(2026, 6, 15));
        plan.UncoveredDays.Last().ShouldBe(D(2026, 6, 30));
    }

    [Fact]
    public void Older_Month_Ignores_A_Benign_Hire_Date_Correction_Outside_The_Month()
        => HrRosterSpanReconciler.PlanOlderMonth(new[] { S(D(2024, 1, 5), null) }, new[] { new RosterSpan(D(2024, 1, 1), null) },
            onLatestRoster: true, monthStart: new DateOnly(2026, 6, 1)).UncoveredDays.ShouldBeEmpty();
}

using System;
using System.Collections.Generic;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class PeriodGroupResolver_Tests
{
    private static readonly DateOnly From = new(2025, 12, 1);
    private static readonly DateOnly To = new(2025, 12, 31);

    private static EmployeeAssignment Assign(Guid groupId, string effective, string? expiry, AssignmentSource source = AssignmentSource.Manual)
        => new(Guid.NewGuid(), null, Guid.NewGuid(), groupId, DateOnly.Parse(effective), expiry == null ? null : DateOnly.Parse(expiry), source, null);

    [Fact]
    public void Mid_Period_Change_Takes_The_Group_Covering_More_Days()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var names = new Dictionary<Guid, string?> { [first] = "甲组", [second] = "乙组" };

        var assignments = new[] { Assign(first, "2025-11-20", "2025-12-15"), Assign(second, "2025-12-16", null) };

        PeriodGroupResolver.DominantGroupId(assignments, From, To, id => names[id]).ShouldBe(second);
    }

    [Fact]
    public void Equal_Coverage_Is_Broken_By_Group_Name_So_Two_Reads_Agree()
    {
        var alpha = Guid.NewGuid(); var beta = Guid.NewGuid();
        var names = new Dictionary<Guid, string?> { [alpha] = "AAA", [beta] = "BBB" };

        // 各覆盖 15 天：12-31 无人覆盖
        var assignments = new[] { Assign(beta, "2025-12-01", "2025-12-15"), Assign(alpha, "2025-12-16", "2025-12-30") };

        PeriodGroupResolver.DominantGroupId(assignments, From, To, id => names[id]).ShouldBe(alpha);
    }

    [Fact]
    public void Only_Days_Where_The_Assignment_Wins_By_Source_Priority_Count()
    {
        var manual = Guid.NewGuid(); var tail = Guid.NewGuid(); var roster = Guid.NewGuid();
        var names = new Dictionary<Guid, string?> { [manual] = "手工组", [tail] = "月末手工组", [roster] = "名册组" };

        // 名册组覆盖整月 31 天，但每天都被手工分配压住
        var assignments = new[]
        {
            Assign(manual, "2025-12-01", "2025-12-27"), Assign(tail, "2025-12-28", null),
            Assign(roster, "2025-12-01", null, AssignmentSource.Roster)
        };

        PeriodGroupResolver.DominantGroupId(assignments, From, To, id => names[id]).ShouldBe(manual);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class DepartmentRuleArbiter_Tests
{
    private static readonly DateOnly Start = new(2026, 1, 1);
    private static readonly Guid Center = new("dddddddd-0000-0000-0000-000000000001");
    private static readonly Guid Dqa = new("dddddddd-0000-0000-0000-000000000002");
    private static readonly Guid Lab = new("dddddddd-0000-0000-0000-000000000003");
    private static readonly Guid GroupOne = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid GroupTwo = new("11111111-0000-0000-0000-000000000002");

    // 研发中心 ⊃ DQA部；检测中心是另一条分支
    private static readonly Dictionary<Guid, Guid?> Parents = new() { [Center] = null, [Dqa] = Center, [Lab] = null };

    private static bool StrictlyMoreSpecific(AssignmentRule a, AssignmentRule b)
    {
        if (a.DepartmentId == b.DepartmentId || !b.IncludeSubDepartments) return false;
        for (var current = Parents[a.DepartmentId!.Value]; current is { } parent; current = Parents[parent])
            if (parent == b.DepartmentId) return true;
        return false;
    }

    private static AssignmentRule Rule(Guid departmentId, Guid groupId, int priority = 0, bool includeSub = false, Guid? id = null)
        => AssignmentRule.ForDepartment(id ?? Guid.NewGuid(), null, groupId, departmentId, includeSub, Start, null, priority);

    [Fact]
    public void Priority_Beats_Specificity_Specificity_Breaks_A_Tie_On_One_Line_And_Branches_At_A_Tie_Conflict_Unless_The_Group_Is_The_Same()
    {
        void Judge(AssignmentRule a, AssignmentRule b, ArbiterVerdict aOverB, ArbiterVerdict bOverA)
        {
            DepartmentRuleArbiter.Judge(a, b, StrictlyMoreSpecific).ShouldBe(aOverB);
            DepartmentRuleArbiter.Judge(b, a, StrictlyMoreSpecific).ShouldBe(bOverA);
        }

        // 同一条线、同档：更具体的赢；档位更高则档位说了算
        Judge(Rule(Dqa, GroupTwo), Rule(Center, GroupOne, includeSub: true), ArbiterVerdict.ThisWins, ArbiterVerdict.Yield);
        Judge(Rule(Center, GroupOne, priority: 1, includeSub: true), Rule(Dqa, GroupTwo), ArbiterVerdict.ThisWins, ArbiterVerdict.Yield);
        // 跨分支：档位高的赢，与深浅无关；同档不同组是冲突，同档同组不算冲突
        Judge(Rule(Lab, GroupOne, priority: 1), Rule(Dqa, GroupTwo), ArbiterVerdict.ThisWins, ArbiterVerdict.Yield);
        DepartmentRuleArbiter.Judge(Rule(Dqa, GroupOne), Rule(Lab, GroupTwo), StrictlyMoreSpecific).ShouldBe(ArbiterVerdict.Conflict);
        DepartmentRuleArbiter.Judge(Rule(Dqa, GroupOne), Rule(Lab, GroupOne), StrictlyMoreSpecific).ShouldBe(ArbiterVerdict.SameGroup);
    }

    [Fact]
    public void A_Rule_That_Yields_Does_Not_Keep_A_Conflict_Alive()
    {
        // 检测中心与 DQA部 跨分支同档不同组本会冲突，但研发中心那条已被 DQA部 压过，只剩 DQA部 与检测中心之争
        var center = Rule(Center, GroupOne, includeSub: true);
        var dqa = Rule(Dqa, GroupOne);
        var lab = Rule(Lab, GroupTwo, priority: 1);

        var resolution = DepartmentRuleArbiter.Resolve(new[] { center, dqa, lab }, StrictlyMoreSpecific);

        resolution.Winner.ShouldBe(lab);
        resolution.Conflicting.ShouldBeEmpty();
    }

    [Fact]
    public void Resolving_Different_Groups_On_Different_Branches_Leaves_No_Winner()
    {
        var dqa = Rule(Dqa, GroupOne);
        var lab = Rule(Lab, GroupTwo);

        var resolution = DepartmentRuleArbiter.Resolve(new[] { dqa, lab }, StrictlyMoreSpecific);

        resolution.Winner.ShouldBeNull();
        resolution.Conflicting.Select(r => r.Id).ShouldBe(new[] { dqa.Id, lab.Id }, ignoreOrder: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_Rules_Pointing_At_The_Same_Group_Keep_The_Person_Under_The_Smaller_Id_Whatever_The_Order(bool smallerFirst)
    {
        var smaller = Rule(Dqa, GroupOne, id: new Guid("00000000-0000-0000-0000-000000000001"));
        var larger = Rule(Lab, GroupOne, id: new Guid("00000000-0000-0000-0000-000000000002"));

        var resolution = DepartmentRuleArbiter.Resolve(smallerFirst ? new[] { smaller, larger } : new[] { larger, smaller }, StrictlyMoreSpecific);

        resolution.Winner.ShouldBe(smaller);
        resolution.Conflicting.ShouldBeEmpty();
    }
}

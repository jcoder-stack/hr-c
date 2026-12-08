using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class AssignmentRule_Tests
{
    private static readonly DateOnly Today = new(2026, 1, 15);
    private static readonly Guid DepartmentId = new("dddddddd-0000-0000-0000-000000000001");
    private static readonly Guid TagId = new("eeeeeeee-0000-0000-0000-000000000001");
    private static readonly Guid GroupId = new("11111111-0000-0000-0000-000000000001");

    private static AssignmentRule DepartmentRule(int priority = 0)
        => AssignmentRule.ForDepartment(Guid.NewGuid(), null, GroupId, DepartmentId, false, Today, null, priority);

    private static AssignmentRule TagRule(int priority = 0)
        => AssignmentRule.ForTag(Guid.NewGuid(), null, GroupId, TagId, Today, null, priority);

    [Fact]
    public void Prioritising_One_Department_Rule_Above_Another_Ranks_It_Just_Above()
    {
        var below = DepartmentRule();
        var above = DepartmentRule();

        above.PrioritiseAbove(below);

        above.Priority.ShouldBe(below.Priority + 1);
    }

    [Fact]
    public void A_Department_Rule_Cannot_Be_Prioritised_Above_A_Tag_Rule()
    {
        var departmentRule = DepartmentRule();
        var tagRule = TagRule();

        var ex = Should.Throw<BusinessException>(() => departmentRule.PrioritiseAbove(tagRule));

        ex.Code.ShouldBe(AttendanceErrorCodes.AssignmentRuleTargetInvalid);
    }
}

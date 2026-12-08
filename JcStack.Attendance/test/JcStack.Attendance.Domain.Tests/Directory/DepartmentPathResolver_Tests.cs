using Shouldly;
using Xunit;

namespace JcStack.Attendance.Directory;

public class DepartmentPathResolver_Tests
{
    [Fact]
    public void Split_Keeps_The_Company_Segment_And_Takes_The_First_Path_Only()
    {
        DepartmentPathResolver.Split("X公司/中心A/部门B;X公司/中心E").ShouldBe(new[] { "X公司", "中心A", "部门B" });
        DepartmentPathResolver.Split(" X公司 / 中心A ").ShouldBe(new[] { "X公司", "中心A" });
        DepartmentPathResolver.Split(null).ShouldBeEmpty();
    }
}

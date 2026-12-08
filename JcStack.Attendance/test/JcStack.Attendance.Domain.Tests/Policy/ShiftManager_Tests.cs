using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Policy;

public class ShiftManager_Tests
{
    [Theory]
    [InlineData(new int[0], 1)]
    [InlineData(new[] { 1, 2, 3 }, 4)]
    [InlineData(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, 1)]
    [InlineData(new[] { 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 7, 7, 8, 8 }, 6)]
    // 迁移前的班次序号为 0，不占任何颜色
    [InlineData(new[] { 0, 0, 1 }, 2)]
    public async Task New_Shift_Gets_The_Least_Used_Color_Lowest_On_Tie(int[] existing, int expected)
    {
        var repo = Substitute.For<IShiftRepository>();
        repo.GetColorIndexesAsync(Arg.Any<CancellationToken>()).Returns(existing.ToList());
        var manager = new ShiftManager(repo, Substitute.For<IAttendanceGroupRepository>());
        var shift = Shift.CreateFree(Guid.NewGuid(), null, "F", "自由");

        await manager.AssignColorAsync(shift);

        shift.ColorIndex.ShouldBe(expected);
    }
}

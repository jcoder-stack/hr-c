using System;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class EfCoreConfigurationChangeTracker_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IConfigurationChangeTracker _tracker;
    private readonly IShiftRepository _shifts;

    public EfCoreConfigurationChangeTracker_Tests()
    {
        _tracker = GetRequiredService<IConfigurationChangeTracker>();
        _shifts = GetRequiredService<IShiftRepository>();
    }

    [Fact]
    public async Task Soft_Deleted_Rows_Still_Count_As_A_Change()
    {
        await WithUnitOfWorkAsync(() => _shifts.InsertAsync(Shift.CreateFree(Guid.NewGuid(), null, "CFG-KEEP", "保留")));
        var doomed = await WithUnitOfWorkAsync(() => _shifts.InsertAsync(Shift.CreateFree(Guid.NewGuid(), null, "CFG-GONE", "删除")));

        // 基线要落在删除之前、待删行创建之后，否则创建时间本身就把时间戳推高了，删除是否被算进来根本测不出来
        var beforeDelete = await WithUnitOfWorkAsync(() => _tracker.GetLastChangedAtAsync());
        beforeDelete.ShouldNotBeNull();

        await WithUnitOfWorkAsync(() => _shifts.DeleteAsync(doomed));

        // 删掉一个班次同样会让排班与核算结果失效，软删行若被过滤掉，时间戳会倒退回删除前，工作台就提示不出来
        var afterDelete = await WithUnitOfWorkAsync(() => _tracker.GetLastChangedAtAsync());
        afterDelete!.Value.ShouldBeGreaterThan(beforeDelete!.Value);
    }
}

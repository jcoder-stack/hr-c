using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ShiftMatchEvidenceLoader_Tests : ShiftMatchTestBase
{
    private ShiftMatchEvidenceLoader Loader => GetRequiredService<ShiftMatchEvidenceLoader>();

    /// <summary>区间后的邻日按晚班时段匹配到再次日 4:00，那段凌晨的上班卡也要取到，否则邻日会被判成挂起、窗口跟着变。</summary>
    [Fact]
    public async Task Loads_CheckIns_Up_To_The_End_Of_The_Next_Day_Night_Range()
    {
        await InsertPunchesAsync((Mon, 2, 1, 30, PunchType.CheckIn));

        var evidence = await WithUnitOfWorkAsync(() => Loader.LoadAsync(new[] { Emp }, Mon, Mon));

        evidence[Emp].CheckIns.Select(c => c.AtLocal).ShouldContain(Mon.AddDays(2).ToDateTime(new TimeOnly(1, 30)));
    }

    /// <summary>邻日晚班时段末尾的上班卡，要连它不满 24 小时的下班卡一起取到，才能判出配上对；否则邻日会退回按第一张卡定班次。</summary>
    [Fact]
    public async Task Loads_The_Checkout_Of_A_Check_In_At_The_End_Of_The_Next_Day_Night_Range()
    {
        await InsertPunchesAsync((Mon, 2, 3, 30, PunchType.CheckIn), (Mon, 3, 1, 0, PunchType.CheckOut));

        var evidence = await WithUnitOfWorkAsync(() => Loader.LoadAsync(new[] { Emp }, Mon, Mon));

        evidence[Emp].CheckIns.Single().Paired.ShouldBeTrue();
    }

    /// <summary>证据只读，整月全员重排时跟踪这些行只会拖慢后续每次变更检测。</summary>
    [Fact]
    public async Task Reads_Evidence_Without_Tracking()
    {
        await InsertPunchesAsync(DayPunches(Mon));

        var tracked = await WithUnitOfWorkAsync(async () =>
        {
            await Loader.LoadAsync(new[] { Emp }, Mon, Mon);
            var db = (DbContext)await GetRequiredService<IDbContextProvider<IAttendanceDbContext>>().GetDbContextAsync();
            return db.ChangeTracker.Entries<PunchRecord>().Count();
        });

        tracked.ShouldBe(0);
    }
}

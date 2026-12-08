using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Policy;

public class ShiftVersionPersistence_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IShiftRepository _shifts;

    public ShiftVersionPersistence_Tests() => _shifts = GetRequiredService<IShiftRepository>();

    [Fact]
    public async Task Version_snapshots_round_trip_and_follow_timeline_replacement()
    {
        // 旧版用固定班加满配置，新版用弹性班，覆盖快照里班段与可空时刻的重建
        var fixedRules = new ShiftRules(
            "白班（旧）", ShiftType.Fixed, new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(12)), new CheckInSegment(1, TimeSpan.FromHours(13), TimeSpan.FromHours(17.5)) },
            10, 5, null, null, null, null, TimeSpan.FromHours(12), TimeSpan.FromHours(13), TimeSpan.FromHours(18), TimeSpan.FromHours(7), TimeSpan.FromHours(20))
        { RestBreaks = new[] { new ShiftRestBreak(TimeSpan.FromHours(10), TimeSpan.FromMinutes(610)) } };
        var flexRules = new ShiftRules(
            "白班", ShiftType.Flexible, Array.Empty<CheckInSegment>(), 0, 0, 2, TimeSpan.FromHours(8), TimeSpan.FromHours(10), 480,
            TimeSpan.FromHours(12), TimeSpan.FromHours(13), null, null, null);

        var id = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            var s = Shift.CreateFree(id, null, "S-VP", "白班");
            s.ReplaceTimeline(new (DateOnly?, ShiftRules)[] { (new DateOnly(2026, 10, 1), fixedRules), (new DateOnly(2026, 11, 1), flexRules) });
            await _shifts.InsertAsync(s);
        });

        await WithUnitOfWorkAsync(async () =>
        {
            var s = await _shifts.GetAsync(id);
            s.Timeline().ShouldBe(new (DateOnly?, ShiftRules)[] { (new DateOnly(2026, 10, 1), fixedRules), (new DateOnly(2026, 11, 1), flexRules) });
            s.AsOf(new DateOnly(2026, 10, 5)).NetWorkMinutes.ShouldBe(500);
            s.ReplaceTimeline(s.Timeline().Append((new DateOnly(2026, 10, 20), fixedRules with { Name = "白班（中）" })).ToList());
            await _shifts.UpdateAsync(s);
        });

        await WithUnitOfWorkAsync(async () =>
        {
            var s = await _shifts.GetAsync(id);
            s.Timeline().Select(e => (e.From, e.Rules.Name)).ShouldBe(new (DateOnly?, string)[]
            {
                (new DateOnly(2026, 10, 1), "白班（旧）"), (new DateOnly(2026, 10, 20), "白班（中）"), (new DateOnly(2026, 11, 1), "白班")
            });
            s.Type.ShouldBe(ShiftType.Flexible);
        });
    }
}

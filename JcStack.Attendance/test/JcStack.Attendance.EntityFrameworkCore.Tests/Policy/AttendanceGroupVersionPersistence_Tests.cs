using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Policy;

public class AttendanceGroupVersionPersistence_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IAttendanceGroupRepository _groups;

    public AttendanceGroupVersionPersistence_Tests() => _groups = GetRequiredService<IAttendanceGroupRepository>();

    private static OvertimeRule Rule(DayKindCategory c) => new(c, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, 240);

    [Fact]
    public async Task Version_snapshots_round_trip_and_follow_timeline_replacement()
    {
        Guid day = Guid.NewGuid(), night = Guid.NewGuid();
        // 旧版用轮换模式加满配置，覆盖快照里每一类值对象的重建
        var rotation = new AttendanceGroupRules(
            "一车间组（旧）", WorkPattern.Rotation(new[] { day, night }, new[] { DayOfWeek.Sunday }, 2, new DateOnly(2026, 9, 28)), "CAL-A", null,
            true, new[] { Rule(DayKindCategory.Workday), Rule(DayKindCategory.RestDay), Rule(DayKindCategory.PublicHoliday) },
            600, 72, false, SettlementMode.PresumedPresent, 30, 60, 15, 30);
        var matched = new AttendanceGroupRules(
            "一车间组", WorkPattern.Weekly(day, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }), null,
            ShiftMatch.Create(new[] { new ShiftMatchCandidate(day, TimeSpan.FromHours(4.5), TimeSpan.FromHours(18)), new ShiftMatchCandidate(night, TimeSpan.FromHours(18), TimeSpan.FromHours(28.5)) }),
            false, Array.Empty<OvertimeRule>(), null, null, true, SettlementMode.System, null, null, null, null);

        var id = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            var g = new AttendanceGroup(id, null, "AG-VP", "一车间组", WorkPattern.Weekly(day, new[] { DayOfWeek.Sunday }), Array.Empty<OvertimeRule>());
            g.ReplaceTimeline(new (DateOnly?, AttendanceGroupRules)[] { (new DateOnly(2026, 10, 1), rotation), (new DateOnly(2026, 11, 1), matched) });
            await _groups.InsertAsync(g);
        });

        await WithUnitOfWorkAsync(async () =>
        {
            var g = await _groups.GetAsync(id);
            g.Timeline().ShouldBe(new (DateOnly?, AttendanceGroupRules)[] { (new DateOnly(2026, 10, 1), rotation), (new DateOnly(2026, 11, 1), matched) });
            g.ReplaceTimeline(g.Timeline().Append((new DateOnly(2026, 10, 20), rotation with { Name = "一车间组（中）" })).ToList());
            await _groups.UpdateAsync(g);
        });

        await WithUnitOfWorkAsync(async () =>
        {
            var g = await _groups.GetAsync(id);
            g.Timeline().Select(e => (e.From, e.Rules.Name)).ShouldBe(new (DateOnly?, string)[]
            {
                (new DateOnly(2026, 10, 1), "一车间组（旧）"), (new DateOnly(2026, 10, 20), "一车间组（中）"), (new DateOnly(2026, 11, 1), "一车间组")
            });
        });
    }
}

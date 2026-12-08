using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Policy;

public class AttendanceGroupVersionFlow_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private readonly IAttendanceGroupAppService _groups;
    private readonly IShiftAppService _shifts;

    public AttendanceGroupVersionFlow_Tests()
    {
        _groups = GetRequiredService<IAttendanceGroupAppService>();
        _shifts = GetRequiredService<IShiftAppService>();
    }

    private static CreateUpdateShiftDto ShiftInput(double start, double end) => new()
    {
        Code = "S-VER", Name = "白班", Type = ShiftType.Fixed,
        Segments = { new() { Index = 0, Start = TimeSpan.FromHours(start), End = TimeSpan.FromHours(end) } },
        LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13)
    };

    private static CreateUpdateAttendanceGroupDto GroupInput(Guid shiftId, string name) => new()
    {
        Code = "AG-VER", Name = name,
        WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shiftId, RestDays = { DayOfWeek.Sunday } }
    };

    [Fact]
    public async Task Rules_saved_from_a_later_date_become_a_new_version_and_read_back_by_date()
    {
        var shift = await _shifts.CreateAsync(ShiftInput(8, 17.5));
        var group = await _groups.CreateAsync(GroupInput(shift.Id, "考勤组7（职能考勤8点）"));
        group.RulesEffectiveFrom.ShouldBeNull();

        var input = GroupInput(shift.Id, "考勤组7（职能考勤8点半）");
        input.EffectiveFrom = Nov1;
        input.LateAbsenceGraceMinutes = 30; input.LateAbsenceStepMinutes = 60;
        await _groups.UpdateAsync(group.Id, input);

        var root = await _groups.GetVersionAsync(group.Id, Nov1);
        root.Name.ShouldBe("考勤组7（职能考勤8点半）");
        root.LateAbsenceGraceMinutes.ShouldBe(30);
        root.RulesEffectiveFrom.ShouldBe(Nov1);
        root.Versions.Select(v => (v.EffectiveFrom, v.Name)).ShouldBe(new[]
        {
            ((DateOnly?)null, "考勤组7（职能考勤8点）"),
            (Nov1, "考勤组7（职能考勤8点半）")
        });
        (await _groups.GetVersionAsync(group.Id, Nov1)).LateAbsenceGraceMinutes.ShouldBe(30);
        // 没有生效日的第一版按它覆盖的任一天读回
        var first = await _groups.GetVersionAsync(group.Id, new DateOnly(2026, 10, 15));
        (first.Name, first.RulesEffectiveFrom, first.LateAbsenceGraceMinutes).ShouldBe(("考勤组7（职能考勤8点）", (DateOnly?)null, (int?)null));

        var shiftInput = ShiftInput(8.5, 18);
        shiftInput.EffectiveFrom = Nov1;
        await _shifts.UpdateAsync(shift.Id, shiftInput);

        var shiftRoot = await _shifts.GetVersionAsync(shift.Id, Nov1);
        shiftRoot.RulesEffectiveFrom.ShouldBe(Nov1);
        shiftRoot.Versions.Select(v => v.EffectiveFrom).ShouldBe(new DateOnly?[] { null, Nov1 });
        (await _shifts.GetVersionAsync(shift.Id, Nov1)).Segments.Single().Start.ShouldBe(TimeSpan.FromHours(8.5));
        (await _shifts.GetVersionAsync(shift.Id, new DateOnly(2026, 10, 15))).Segments.Single().Start.ShouldBe(TimeSpan.FromHours(8));

        (await _groups.DeleteVersionAsync(group.Id, Nov1)).Items.ShouldBeEmpty();
        var afterDelete = await _groups.GetAsync(group.Id);
        afterDelete.Name.ShouldBe("考勤组7（职能考勤8点）");
        afterDelete.Versions.Count.ShouldBe(1);
    }
}

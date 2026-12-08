using System;
using JcStack.Attendance.EntityFrameworkCore;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Policy;

public class AttendanceGroupShiftMatch_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IAttendanceGroupAppService _groups;
    private readonly IShiftAppService _shifts;

    public AttendanceGroupShiftMatch_Tests()
    {
        _groups = GetRequiredService<IAttendanceGroupAppService>();
        _shifts = GetRequiredService<IShiftAppService>();
    }

    private async Task<Guid> CreateShiftAsync(string code, ShiftType type, double start, double end)
    {
        var dto = new CreateUpdateShiftDto { Code = code, Name = code, Type = type };
        if (type == ShiftType.Fixed)
            dto.Segments.Add(new() { Index = 0, Start = TimeSpan.FromHours(start), End = TimeSpan.FromHours(end) });
        return (await _shifts.CreateAsync(dto)).Id;
    }

    private static ShiftMatchDto Match(params (Guid Shift, double From, double To)[] items)
    {
        var dto = new ShiftMatchDto();
        foreach (var (shift, from, to) in items)
            dto.Candidates.Add(new() { ShiftId = shift, WindowStart = TimeSpan.FromHours(from), WindowEnd = TimeSpan.FromHours(to) });
        return dto;
    }

    private static CreateUpdateAttendanceGroupDto GroupDto(string code, Guid patternShift, ShiftMatchDto? match) => new()
    {
        Code = code, Name = code, ShiftMatch = match,
        WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = patternShift, RestDays = { DayOfWeek.Sunday } },
        OvertimeRules =
        {
            new() { Category = DayKindCategory.Workday, Multiplier = 1m },
            new() { Category = DayKindCategory.RestDay, Multiplier = 1m },
            new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m }
        }
    };

    private static CreateUpdateAttendanceGroupDto ToUpdate(AttendanceGroupDto g, ShiftMatchDto? match)
    {
        var dto = GroupDto(g.Code, g.WorkPattern.ShiftId!.Value, match);
        dto.RecalculateAfterSave = false;
        return dto;
    }

    [Fact]
    public async Task ShiftMatch_Round_Trips_E4()
    {
        var day = await CreateShiftAsync("SM-E4-D", ShiftType.Fixed, 8, 12);
        var night = await CreateShiftAsync("SM-E4-N", ShiftType.Fixed, 20, 23);
        var created = await _groups.CreateAsync(GroupDto("SM-E4", day, Match((day, 4, 14), (night, 14, 28))));

        var read = await _groups.GetAsync(created.Id);

        read.ShiftMatch.ShouldNotBeNull();
        read.ShiftMatch.Candidates.Select(c => (c.ShiftId, c.WindowStart, c.WindowEnd)).ShouldBe(new[]
        {
            (day, TimeSpan.FromHours(4), TimeSpan.FromHours(14)),
            (night, TimeSpan.FromHours(14), TimeSpan.FromHours(28))
        });
    }

    [Fact]
    public async Task Free_Shift_Candidate_Is_Rejected_V3()
    {
        var day = await CreateShiftAsync("SM-V3-D", ShiftType.Fixed, 8, 12);
        var free = await CreateShiftAsync("SM-V3-F", ShiftType.Free, 0, 0);

        var ex = await Should.ThrowAsync<BusinessException>(() => _groups.CreateAsync(GroupDto("SM-V3", day, Match((day, 4, 14), (free, 14, 28)))));

        ex.Code.ShouldBe(AttendanceErrorCodes.ShiftMatchInvalid);
        ex.Data["Reason"].ShouldBe("FreeShiftCandidate");
    }

    [Fact]
    public async Task Referenced_Candidate_Shift_Cannot_Be_Deleted_V10()
    {
        var day = await CreateShiftAsync("SM-V10-D", ShiftType.Fixed, 8, 12);
        var night = await CreateShiftAsync("SM-V10-N", ShiftType.Fixed, 20, 23);
        await _groups.CreateAsync(GroupDto("SM-V10", day, Match((day, 4, 14), (night, 14, 28))));

        var ex = await Should.ThrowAsync<BusinessException>(() => _shifts.DeleteAsync(night));

        ex.Code.ShouldBe(AttendanceErrorCodes.ShiftInUse);
    }

    [Fact]
    public async Task Changing_ShiftMatch_Is_A_Calculation_Affecting_Change()
    {
        var day = await CreateShiftAsync("SM-CH-D", ShiftType.Fixed, 8, 12);
        var night = await CreateShiftAsync("SM-CH-N", ShiftType.Fixed, 20, 23);
        var created = await _groups.CreateAsync(GroupDto("SM-CH", day, Match((day, 4, 14), (night, 14, 28))));

        var same = await _groups.GetUpdateImpactAsync(created.Id, ToUpdate(created, Match((night, 14, 28), (day, 4, 14))));
        var moved = await _groups.GetUpdateImpactAsync(created.Id, ToUpdate(created, Match((day, 4, 12), (night, 12, 28))));

        same.ChangedFields.ShouldNotContain("ShiftMatch");
        moved.ChangedFields.ShouldContain("ShiftMatch");
    }

    [Fact]
    public async Task Removing_ShiftMatch_Persists_Null()
    {
        var day = await CreateShiftAsync("SM-NULL-D", ShiftType.Fixed, 8, 12);
        var night = await CreateShiftAsync("SM-NULL-N", ShiftType.Fixed, 20, 23);
        var created = await _groups.CreateAsync(GroupDto("SM-NULL", day, Match((day, 4, 14), (night, 14, 28))));

        await _groups.UpdateAsync(created.Id, ToUpdate(created, null));

        (await _groups.GetAsync(created.Id)).ShiftMatch.ShouldBeNull();
    }

    /// <summary>更新前的变更比较不能先于领域校验崩掉：重复班次与缺候选都要以匹配配置无效报给调用方，而不是 500。</summary>
    [Theory]
    [InlineData("DuplicateShift")]
    [InlineData("NullCandidates")]
    public async Task Invalid_Candidates_On_Update_Surface_As_ShiftMatchInvalid(string scenario)
    {
        var day = await CreateShiftAsync("SM-BAD-D-" + scenario[..4], ShiftType.Fixed, 8, 12);
        var night = await CreateShiftAsync("SM-BAD-N-" + scenario[..4], ShiftType.Fixed, 20, 23);
        var created = await _groups.CreateAsync(GroupDto("SM-BAD-" + scenario[..4], day, Match((day, 4, 14), (night, 14, 28))));
        var bad = scenario == "DuplicateShift" ? Match((day, 4, 14), (day, 14, 28)) : new ShiftMatchDto { Candidates = null! };

        var impact = await _groups.GetUpdateImpactAsync(created.Id, ToUpdate(created, bad));
        var ex = await Should.ThrowAsync<BusinessException>(() => _groups.UpdateAsync(created.Id, ToUpdate(created, bad)));

        impact.ChangedFields.ShouldContain("ShiftMatch", scenario);
        ex.Code.ShouldBe(AttendanceErrorCodes.ShiftMatchInvalid, scenario);
    }
}

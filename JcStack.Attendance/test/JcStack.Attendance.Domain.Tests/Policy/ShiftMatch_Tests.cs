using System;
using System.Linq;
using JcStack.Attendance.Policy;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Policy;

public class ShiftMatch_Tests
{
    private static readonly Guid DayId = Guid.NewGuid();
    private static readonly Guid NightId = Guid.NewGuid();
    private static readonly Guid OtherId = Guid.NewGuid();
    private static TimeSpan H(double h) => TimeSpan.FromHours(h);
    private static ShiftMatchCandidate C(Guid id, double s, double e) => new(id, H(s), H(e));

    private static OvertimeRule[] Rules => new[]
    {
        new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, null),
        new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, null),
        new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, null)
    };

    private static AttendanceGroup GroupOf(WorkPattern p) => new(Guid.NewGuid(), null, "G", "组", p, Rules);
    private static ShiftMatch DayNight => ShiftMatch.Create(new[] { C(DayId, 4, 14), C(NightId, 14, 28) });

    public static TheoryData<string, ShiftMatchCandidate[]> Invalid => new()
    {
        { "V1 single candidate", new[] { C(DayId, 4, 14) } },
        { "V2 duplicate shift", new[] { C(DayId, 4, 14), C(DayId, 14, 28) } },
        { "V4 start >= end", new[] { C(DayId, 14, 14), C(NightId, 15, 28) } },
        { "V4 end > 48h", new[] { C(DayId, 4, 14), C(NightId, 20, 49) } },
        { "V4 start < 0", new[] { C(DayId, -1, 14), C(NightId, 14, 20) } },
        { "V5 overlap", new[] { C(DayId, 4, 14), C(NightId, 13, 28) } },
        { "V6 span > 24h", new[] { C(DayId, 4, 14), C(NightId, 14, 29) } },
    };

    [Theory, MemberData(nameof(Invalid))]
    public void Rejects_Invalid_Configuration(string id, ShiftMatchCandidate[] candidates)
    {
        var ex = Should.Throw<BusinessException>(() => ShiftMatch.Create(candidates));
        ex.Code.ShouldBe(AttendanceErrorCodes.ShiftMatchInvalid, id);
    }

    [Fact] public void Allows_Gaps_V9()
    {
        var m = ShiftMatch.Create(new[] { C(DayId, 5, 14), C(NightId, 14, 28) });
        m.CandidateAt(H(4.5)).ShouldBeNull();
        m.CandidateAt(H(14))!.ShiftId.ShouldBe(NightId);
        m.CandidateAt(H(5))!.ShiftId.ShouldBe(DayId);
        m.RangeStart.ShouldBe(H(5)); m.RangeEnd.ShouldBe(H(28));
    }

    public static TheoryData<string, WorkPattern> BadPatterns => new()
    {
        { "V7 weekly shift not in candidates", WorkPattern.Weekly(OtherId, new[] { DayOfWeek.Sunday }) },
        { "V8 rotation", WorkPattern.Rotation(new[] { DayId, NightId }, new[] { DayOfWeek.Sunday }, 1, new DateOnly(2026, 6, 1)) },
        { "V8 cycle", WorkPattern.Cycle(new Guid?[] { DayId, NightId }, new DateOnly(2026, 6, 1)) },
    };

    [Theory, MemberData(nameof(BadPatterns))]
    public void Group_Rejects_ShiftMatch_V7_V8(string id, WorkPattern pattern)
    {
        var g = GroupOf(WorkPattern.Weekly(DayId, new[] { DayOfWeek.Sunday }));
        if (id.StartsWith("V8")) g.SetWorkPattern(pattern);
        else g = GroupOf(pattern);
        var ex = Should.Throw<BusinessException>(() => g.SetShiftMatch(DayNight));
        ex.Code.ShouldBe(AttendanceErrorCodes.ShiftMatchInvalid, id);
    }

    [Fact] public void Group_Rejects_Pattern_Change_That_Leaves_Candidates()
    {
        var g = GroupOf(WorkPattern.Weekly(DayId, new[] { DayOfWeek.Sunday }));
        g.SetShiftMatch(DayNight);
        var ex = Should.Throw<BusinessException>(() => g.SetWorkPattern(WorkPattern.Weekly(OtherId, new[] { DayOfWeek.Sunday })));
        ex.Code.ShouldBe(AttendanceErrorCodes.ShiftMatchInvalid);
        g.WorkPattern.ShiftId.ShouldBe(DayId);
    }

    [Fact] public void ReferencedShiftIds_Include_Candidates()
    {
        var g = GroupOf(WorkPattern.Weekly(DayId, new[] { DayOfWeek.Sunday }));
        g.ReferencedShiftIds.ShouldBe(new[] { DayId });
        g.SetShiftMatch(DayNight);
        g.ReferencedShiftIds.OrderBy(x => x).ShouldBe(new[] { DayId, NightId }.OrderBy(x => x));
        g.SetShiftMatch(null);
        g.ShiftMatch.ShouldBeNull();
    }
}

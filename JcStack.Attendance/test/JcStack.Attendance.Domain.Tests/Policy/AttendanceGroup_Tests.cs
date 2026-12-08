using System;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Policy;

public class AttendanceGroup_Tests
{
    private static WorkPattern Pattern() => WorkPattern.Weekly(Guid.NewGuid(), new[] { DayOfWeek.Saturday, DayOfWeek.Sunday });

    private static OvertimeRule Rule(DayKindCategory category) => new(category, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null);

    private static IReadOnlyList<OvertimeRule> ThreeRules() => new[]
    {
        Rule(DayKindCategory.Workday), Rule(DayKindCategory.RestDay), Rule(DayKindCategory.PublicHoliday)
    };

    [Fact]
    public void Overtime_Rules_May_Be_Empty_On_Creation_Or_Cleared_Later()
    {
        // 没有配加班规则就等于没有这条规则，不该逼着 HR 在建组时随手凑三条
        new AttendanceGroup(Guid.NewGuid(), null, "AG-1", "组一", Pattern(), Array.Empty<OvertimeRule>()).OvertimeRules.ShouldBeEmpty();

        var group = new AttendanceGroup(Guid.NewGuid(), null, "AG-2", "组二", Pattern(), ThreeRules());
        group.OvertimeRules.Count.ShouldBe(3);
        group.SetOvertimeRules(Array.Empty<OvertimeRule>());
        group.OvertimeRules.ShouldBeEmpty();
    }

    [Fact]
    public void Setting_A_Nonempty_List_Still_Requires_Exactly_Three_Distinct_Categories()
    {
        var group = new AttendanceGroup(Guid.NewGuid(), null, "AG-3", "组三", Pattern(), Array.Empty<OvertimeRule>());

        Should.Throw<BusinessException>(() => group.SetOvertimeRules(new[] { Rule(DayKindCategory.Workday), Rule(DayKindCategory.RestDay) }))
            .Code.ShouldBe(AttendanceErrorCodes.OvertimeRulesIncomplete);
        Should.Throw<BusinessException>(() => group.SetOvertimeRules(new[] { Rule(DayKindCategory.Workday), Rule(DayKindCategory.Workday), Rule(DayKindCategory.PublicHoliday) }))
            .Code.ShouldBe(AttendanceErrorCodes.OvertimeRulesIncomplete);
    }

    // 容忍只配合向下取整，且要小于取整单位
    [Theory]
    [InlineData(60, RoundingMode.Up, 5)]
    [InlineData(60, RoundingMode.Nearest, 5)]
    [InlineData(0, RoundingMode.Down, 5)]
    [InlineData(60, RoundingMode.Down, 0)]
    [InlineData(60, RoundingMode.Down, 60)]
    public void Rounding_Tolerance_Requires_Round_Down_And_Less_Than_The_Unit(int unit, RoundingMode mode, int tolerance)
        => Should.Throw<BusinessException>(() => new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, unit, mode, null, null, tolerance))
            .Code.ShouldBe(AttendanceErrorCodes.OvertimeRulesIncomplete);

    [Fact]
    public void Enabling_Overtime_Requires_Three_Rules()
    {
        var group = new AttendanceGroup(Guid.NewGuid(), null, "AG-OT", "加班组", Pattern(), Array.Empty<OvertimeRule>());
        Should.Throw<BusinessException>(() => group.SetOvertimeEnabled(true)).Code.ShouldBe(AttendanceErrorCodes.OvertimeRulesIncomplete);
        group.OvertimeEnabled.ShouldBeFalse();

        group.SetOvertimeRules(ThreeRules());
        group.SetOvertimeEnabled(true);
        group.OvertimeEnabled.ShouldBeTrue();

        Should.Throw<BusinessException>(() => group.SetOvertimeRules(Array.Empty<OvertimeRule>())).Code.ShouldBe(AttendanceErrorCodes.OvertimeRulesIncomplete);
        group.OvertimeRules.Count.ShouldBe(3);

        group.SetOvertimeEnabled(false);
        group.SetOvertimeRules(Array.Empty<OvertimeRule>());
        group.OvertimeRules.ShouldBeEmpty();
    }
}

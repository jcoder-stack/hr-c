using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JcStack.Attendance.Policy;
using NSubstitute;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class PeriodOvertimeColumn_Tests
{
    private static readonly AttendancePeriod October = new(Guid.NewGuid(), null, "2026-10", new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31));

    /// <summary>逐日明细是否出加班列：周期内任一天所在的那一版开了加班统计就出，周期外的版本不算。</summary>
    [Theory]
    [InlineData("2026-10-16", true, false, true)]   // 前半月开、后半月关（组上最新一版关）
    [InlineData("2026-10-16", false, true, true)]
    [InlineData("2026-09-01", true, false, false)]  // 开着的那一版在周期之前就结束了
    [InlineData("2026-11-01", false, true, false)]  // 开着的那一版在周期之后才生效
    public async Task Overtime_column_shown_when_any_version_in_period_enabled(string change, bool before, bool after, bool shown)
    {
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G", "G", WorkPattern.Weekly(Guid.NewGuid(), new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }), OvertimeRules());
        var rules = group.CurrentRules();
        group.ReplaceTimeline(new List<(DateOnly?, AttendanceGroupRules)>
        {
            (null, rules with { OvertimeEnabled = before }),
            (DateOnly.Parse(change), rules with { OvertimeEnabled = after })
        });
        var groups = Substitute.For<IAttendanceGroupRepository>();
        groups.GetListAsync().ReturnsForAnyArgs(new List<AttendanceGroup> { group });

        (await PeriodOvertimeColumn.IsShownAsync(groups, October)).ShouldBe(shown);
    }

    private static IReadOnlyList<OvertimeRule> OvertimeRules() => new[]
    {
        new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, null),
        new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, null),
        new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, null)
    };
}

using System;
using System.Linq;
using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>考勤统计的部门出勤率按分子之和 ÷ 分母之和合，人按所选最近一个月的部门归；只相加计数，不设阈值。</summary>
public class AttendanceStatistics_Tests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();

    private static StatisticsEntry Entry(int month, Guid id, string dept, decimal numerator, int denominator, int late = 0, bool manual = false)
        => new(month, id, dept, PayType.Monthly, manual, manual ? 0 : numerator, manual ? 0 : denominator, late, late * 10, 0, 0, 0m);

    [Fact]
    public void Department_rate_sums_numerators_and_denominators_and_skips_manual_people()
    {
        var entries = new[]
        {
            Entry(0, A, "装配", 20m, 22, late: 2),
            Entry(0, B, "装配", 10m, 20, late: 1),
            Entry(0, C, "装配", 0m, 0, manual: true)
        };

        var dept = AttendanceStatistics.Departments(entries, 1).First(d => !d.IsTotal);

        dept.RateNumerator.ShouldBe(30m);
        dept.RateDenominator.ShouldBe(42);
        dept.Rate.ShouldBe(30m / 42m);
        dept.Headcount.ShouldBe(3);
        dept.LateCount.ShouldBe(3);
        dept.LateEmployees.ShouldBe(2);
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(3, null)]
    public void Previous_late_count_only_when_one_month_is_selected(int months, int? expected)
    {
        var entries = new[] { Entry(0, A, "装配", 20m, 22, late: 2), Entry(1, A, "装配", 21m, 22, late: 4), Entry(2, A, "装配", 21m, 22, late: 1) };

        AttendanceStatistics.Departments(entries, months).Single(d => d.IsTotal).PreviousLateCount.ShouldBe(expected);
    }

    [Fact]
    public void Several_months_add_up_under_the_latest_department_with_late_trend_oldest_first()
    {
        var entries = new[] { Entry(0, A, "质检", 20m, 22, late: 3), Entry(2, A, "装配", 18m, 21, late: 1) };

        var person = AttendanceStatistics.People(entries, 3, 3).ShouldHaveSingleItem();

        person.Department.ShouldBe("质检");
        person.RateNumerator.ShouldBe(38m);
        person.RateDenominator.ShouldBe(43);
        person.LateCount.ShouldBe(4);
        person.LateByMonth.ShouldBe(new int?[] { 1, null, 3 });
    }
}

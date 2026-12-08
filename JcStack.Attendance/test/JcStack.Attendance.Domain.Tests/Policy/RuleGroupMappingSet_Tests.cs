using System;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Policy;

public class RuleGroupMappingSet_Tests
{
    private static readonly Guid Group6 = Guid.NewGuid();
    private static readonly Guid Group10 = Guid.NewGuid();

    private static RuleGroupMapping Row(string name, Guid? groupId, string from, string? to = null)
        => new(Guid.NewGuid(), null, name, groupId, DateOnly.Parse(from), to == null ? null : DateOnly.Parse(to));

    private static RuleGroupMappingSet Set(params RuleGroupMapping[] rows) => new(rows);

    private static readonly RuleGroupMappingSet October = Set(
        Row("考勤组6", Group6, "2026-10-01"),
        Row("测试", null, "2026-10-01"),
        Row("考勤组10", Group10, "2026-11-03"));

    [Theory]
    [InlineData("考勤组6（职能考勤9点）（二）", "2026-10-10", MappingOutcome.Mapped)]
    [InlineData("考勤组6", "2026-09-30", MappingOutcome.Unregistered)]
    [InlineData("测试", "2026-10-15", MappingOutcome.Ignored)]
    [InlineData("考勤组10（销售考勤）", "2026-11-02", MappingOutcome.Unregistered)]
    [InlineData("考勤组10（销售考勤）", "2026-11-03", MappingOutcome.Mapped)]
    [InlineData(null, "2026-10-10", MappingOutcome.Unregistered)]
    [InlineData("  ", "2026-10-10", MappingOutcome.Unregistered)]
    public void Resolve_by_date(string? name, string date, MappingOutcome expected)
        => October.Resolve(name, DateOnly.Parse(date)).Outcome.ShouldBe(expected);

    [Fact]
    public void Mapped_and_ignored_carry_the_group()
    {
        October.Resolve("考勤组6(二)", new DateOnly(2026, 10, 10)).GroupId.ShouldBe(Group6);
        October.Resolve("测试", new DateOnly(2026, 10, 10)).GroupId.ShouldBeNull();
    }

    [Theory]
    [InlineData("2026-09-30", MappingOutcome.Mapped)]
    [InlineData("2026-10-01", MappingOutcome.Unregistered)]
    public void Closed_range_ends_on_its_last_day(string date, MappingOutcome expected)
        => Set(Row("考勤组6", Group6, "2026-09-01", "2026-09-30")).Resolve("考勤组6", DateOnly.Parse(date)).Outcome.ShouldBe(expected);

    [Fact]
    public void Exact_name_row_wins_over_key_row()
    {
        var sales = Guid.NewGuid();
        var set = Set(Row("考勤组6", Group6, "2026-10-01"), Row("考勤组6（销售）", sales, "2026-10-01"));
        var day = new DateOnly(2026, 10, 10);

        set.Resolve(" 考勤组6（销售） ", day).GroupId.ShouldBe(sales);
        set.Resolve("考勤组6（职能）", day).GroupId.ShouldBe(Group6);
    }

    [Fact]
    public void Exact_row_outside_its_range_falls_back_to_key_row()
    {
        var sales = Guid.NewGuid();
        var set = Set(Row("考勤组6", Group6, "2026-10-01"), Row("考勤组6（销售）", sales, "2026-11-01"));

        set.Resolve("考勤组6（销售）", new DateOnly(2026, 10, 10)).GroupId.ShouldBe(Group6);
    }

    [Theory]
    // 企微把规则改了名、新名字没登记：同一个规则 id 以前叫「考勤组6…」，沿用它的登记
    [InlineData("职能九点组", "2026-11-10", true)]
    // 改名前的登记那天已失效：兜底也对不上，仍是未登记
    [InlineData("职能九点组", "2026-09-10", false)]
    // 没有共用 id 的陌生名字不受影响
    [InlineData("新规则", "2026-11-10", false)]
    public void An_unregistered_name_follows_the_names_its_rule_id_had_before(string name, string date, bool mapped)
    {
        var set = new RuleGroupMappingSet(new[] { Row("考勤组6", Group6, "2026-10-01") },
            new[] { (12L, "考勤组6（职能考勤9点）（二）"), (12L, "职能九点组"), (30L, "新规则") });

        var result = set.Resolve(name, DateOnly.Parse(date));

        result.Outcome.ShouldBe(mapped ? MappingOutcome.Mapped : MappingOutcome.Unregistered);
        if (mapped) result.GroupId.ShouldBe(Group6);
    }

    [Fact]
    public void A_registered_name_wins_over_what_its_rule_id_used_to_map_to()
    {
        // 原来对应组6的那条规则被改名为「考勤组10…」：HR 登记的名字说了算，id 只在名字没登记时兜底
        var set = new RuleGroupMappingSet(new[] { Row("考勤组6", Group6, "2026-10-01"), Row("考勤组10", Group10, "2026-10-01") },
            new[] { (12L, "考勤组6（职能考勤9点）"), (12L, "考勤组10（销售考勤）") });

        set.Resolve("考勤组10（销售考勤）", new DateOnly(2026, 11, 10)).GroupId.ShouldBe(Group10);
    }

    [Fact]
    public void Change_dates_include_the_registrations_reached_through_the_rule_id()
    {
        var set = new RuleGroupMappingSet(new[] { Row("考勤组6", Group6, "2026-10-01", "2026-11-20") },
            new[] { (12L, "考勤组6（职能考勤9点）"), (12L, "职能九点组") });

        set.ChangeDates("职能九点组").ShouldBe(new[] { new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 21) });
    }
}

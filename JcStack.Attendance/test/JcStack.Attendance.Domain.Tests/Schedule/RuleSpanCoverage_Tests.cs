using System;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class RuleSpanCoverage_Tests
{
    private static DateOnly D(int month, int day) => new(2026, month, day);

    private static EmployeeRuleSpan Span(Guid employeeId, string name, DateOnly from, DateOnly to) => new(Guid.NewGuid(), null, employeeId, name, from, to);

    private static RuleGroupMapping Row(string name, Guid? groupId, DateOnly from, DateOnly? to = null) => new(Guid.NewGuid(), null, name, groupId, from, to);

    [Fact]
    public void Unregistered_lists_each_rule_name_with_people_and_first_unregistered_day()
    {
        var (a, b, c, d, e) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var mappings = new RuleGroupMappingSet(new[]
        {
            Row("考勤组6", Guid.NewGuid(), D(10, 1)),
            Row("测试", null, D(10, 1)),
            Row("考勤组11", Guid.NewGuid(), D(11, 15)),
            Row("考勤组12", Guid.NewGuid(), D(10, 1), D(11, 10)),
        });
        var spans = new[]
        {
            Span(a, "考勤组10（销售考勤）", D(11, 3), D(11, 5)),
            Span(b, "考勤组10（销售考勤）", D(11, 10), D(11, 12)),
            // 最后一段向后延续：10 月观测到的规则 11 月照样按它算
            Span(c, "考勤组10（二）", D(10, 20), D(10, 25)),
            // 登记从 11/15 起，之前那几天未登记
            Span(d, "考勤组11", D(11, 1), D(11, 30)),
            // 登记 11/10 失效，之后未登记
            Span(e, "考勤组12", D(11, 1), D(11, 30)),
            // 已对应与登记为忽略的不列
            Span(e, "考勤组6（职能）", D(10, 1), D(10, 31)),
            Span(a, "测试", D(11, 1), D(11, 2)),
        };

        var rows = RuleSpanCoverage.Unregistered(spans, mappings, D(11, 1), D(11, 30));

        rows.ShouldBe(new[]
        {
            new UnregisteredRuleName("考勤组10（二）", "考勤组10", 1, D(11, 1)),
            new UnregisteredRuleName("考勤组11", "考勤组11", 1, D(11, 1)),
            new UnregisteredRuleName("考勤组10（销售考勤）", "考勤组10", 2, D(11, 3)),
            new UnregisteredRuleName("考勤组12", "考勤组12", 1, D(11, 11)),
        });
    }

    [Fact]
    public void Unregistered_skips_a_name_that_expired_in_a_gap_before_a_different_rule()
    {
        // 登记 10/31 失效，11/1–11/9 没有观测，11/10 起是另一条规则：那几天没人被观测到用旧名字
        var a = Guid.NewGuid();
        var mappings = new RuleGroupMappingSet(new[]
        {
            Row("考勤组12", Guid.NewGuid(), D(10, 1), D(10, 31)),
            Row("考勤组6", Guid.NewGuid(), D(10, 1)),
        });
        var spans = new[]
        {
            Span(a, "考勤组12", D(10, 1), D(10, 30)),
            Span(a, "考勤组6", D(11, 10), D(11, 30)),
        };

        RuleSpanCoverage.Unregistered(spans, mappings, D(11, 1), D(11, 30)).ShouldBeEmpty();
    }

    [Fact]
    public void Unregistered_ignores_days_before_the_wecom_rule_start_date()
    {
        var employee = Guid.NewGuid();
        var mappings = new RuleGroupMappingSet(new[] { Row("考勤组6", Guid.NewGuid(), D(11, 1)) }, null, D(11, 1));

        var rows = RuleSpanCoverage.Unregistered(new[] { Span(employee, "考勤组6（职能考勤9点）", D(10, 1), D(11, 20)) }, mappings, D(10, 1), D(11, 30));

        rows.ShouldBeEmpty();
    }
}

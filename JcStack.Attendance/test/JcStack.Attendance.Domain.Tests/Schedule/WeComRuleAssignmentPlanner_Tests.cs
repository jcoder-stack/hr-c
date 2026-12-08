using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class WeComRuleAssignmentPlanner_Tests
{
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly Guid Machining = Guid.NewGuid();
    private static readonly Guid Office9 = Guid.NewGuid();
    private static readonly Guid Office8 = Guid.NewGuid();
    private static readonly Guid Sales = Guid.NewGuid();

    private static DateOnly D(int month, int day) => new(2026, month, day);

    private static RuleGroupMapping Row(string name, Guid? groupId, DateOnly from, DateOnly? to = null) => new(Guid.NewGuid(), null, name, groupId, from, to);

    private static RuleGroupMappingSet Mappings(params RuleGroupMapping[] extra) => new(new[]
    {
        Row("考勤组3", Machining, D(10, 1)),
        Row("考勤组6", Office9, D(10, 1)),
        Row("考勤组7", Office8, D(10, 1)),
        Row("测试", null, D(10, 1)),
    }.Concat(extra));

    private static EmployeeRuleSpan Span(string name, DateOnly from, DateOnly to) => new(Guid.NewGuid(), null, Emp, name, from, to);

    private static EmployeeAssignment Existing(Guid groupId, DateOnly from, DateOnly? to)
        => new(Guid.NewGuid(), null, Emp, groupId, from, to, AssignmentSource.WeComRule, null);

    private static IReadOnlyList<AssignmentSegment> Plan(RuleGroupMappingSet mappings, DateOnly rewriteFrom, IReadOnlyList<EmployeeAssignment> existing, params EmployeeRuleSpan[] spans)
        => WeComRuleAssignmentPlanner.Plan(existing, spans, mappings, rewriteFrom);

    [Fact]
    public void Planner_starts_at_the_wecom_rule_start_date_and_drops_earlier_rows()
    {
        // 10 月按花名册、11 月起按企微规则：对应表从 10-01 起（花名册 10 月要用），企微规则分配只从 11-01 起
        var mappings = new RuleGroupMappingSet(new[] { Row("考勤组6", Office9, D(10, 1)) }, null, D(11, 1));
        var stale = Existing(Office9, D(10, 5), null);

        var plan = Plan(mappings, D(10, 1), [stale], Span("考勤组6（职能考勤9点）（二）", D(10, 5), D(11, 20)));

        plan.ShouldBe(new[] { new AssignmentSegment(null, Office9, D(11, 1), null) });
    }

    [Fact]
    public void Planner_switches_group_mid_month()
    {
        // 10/4 是休息日、企微导出里没有：前一段延续到下一段开始
        var plan = Plan(Mappings(), D(10, 1), [],
            Span("考勤组3（一车间考勤）", D(10, 1), D(10, 3)),
            Span("考勤组6（职能考勤9点）（二）", D(10, 5), D(10, 31)));

        plan.ShouldBe(new[]
        {
            new AssignmentSegment(null, Machining, D(10, 1), D(10, 4)),
            new AssignmentSegment(null, Office9, D(10, 5), null),
        });
    }

    [Fact]
    public void Planner_strips_parentheses_so_rest_day_names_do_not_split()
    {
        var plan = Plan(Mappings(), D(10, 1), [],
            Span("考勤组7（职能考勤8点）（三）", D(10, 5), D(10, 9)),
            Span("考勤组7（职能考勤8点半）（三）", D(10, 10), D(10, 11)),
            Span("考勤组7（职能考勤8点）（三）", D(10, 12), D(10, 16)));

        plan.ShouldBe(new[] { new AssignmentSegment(null, Office8, D(10, 5), null) });
    }

    [Fact]
    public void Planner_splits_span_at_mapping_boundary()
    {
        // 企微 11/3 起挂「考勤组10」，对应表从 11/5 才有：11/3–11/4 不生成，落到下一级来源
        var plan = Plan(Mappings(Row("考勤组10", Sales, D(11, 5))), D(10, 1), [],
            Span("考勤组6（职能考勤9点）", D(10, 1), D(11, 2)),
            Span("考勤组10（销售考勤）", D(11, 3), D(11, 20)));

        plan.ShouldBe(new[]
        {
            new AssignmentSegment(null, Office9, D(10, 1), D(11, 2)),
            new AssignmentSegment(null, Sales, D(11, 5), null),
        });
    }

    [Fact]
    public void Planner_stops_carrying_a_name_whose_registration_changed_before_a_different_rule()
    {
        // 9 月末还是「考勤组6」（当时登记一车间），10/1–10/6 没有记录，10/7 起是另一条规则；
        // 「考勤组6」10/1 起改登记为职能：没有观测证明他跟着名字换了组，10/1–10/6 落到下一级来源
        var mappings = new RuleGroupMappingSet(new[]
        {
            Row("考勤组6", Machining, D(9, 1), D(9, 30)),
            Row("考勤组6", Office9, D(10, 1)),
            Row("考勤组4", Sales, D(10, 1)),
        });

        var plan = Plan(mappings, D(9, 1), [],
            Span("考勤组6", D(9, 1), D(9, 30)),
            Span("考勤组4（一车间考勤晚班）", D(10, 7), D(10, 31)));

        plan.ShouldBe(new[]
        {
            new AssignmentSegment(null, Machining, D(9, 1), D(9, 30)),
            new AssignmentSegment(null, Sales, D(10, 7), null),
        });
    }

    [Fact]
    public void Planner_bridges_same_rule_across_a_registration_change()
    {
        // 两头去括号后同名：后一头的观测证明他还在这条规则下，空档按换登记那天切开
        var mappings = new RuleGroupMappingSet(new[]
        {
            Row("考勤组6", Machining, D(9, 1), D(9, 30)),
            Row("考勤组6", Office9, D(10, 1)),
        });

        var plan = Plan(mappings, D(9, 1), [],
            Span("考勤组6", D(9, 1), D(9, 28)),
            Span("考勤组6（职能考勤9点）（二）", D(10, 7), D(10, 31)));

        plan.ShouldBe(new[]
        {
            new AssignmentSegment(null, Machining, D(9, 1), D(9, 30)),
            new AssignmentSegment(null, Office9, D(10, 1), null),
        });
    }

    [Fact]
    public void Planner_keeps_carrying_when_the_name_is_re_registered_to_the_same_group()
    {
        var mappings = new RuleGroupMappingSet(new[]
        {
            Row("考勤组3", Machining, D(9, 1), D(9, 30)),
            Row("考勤组3", Machining, D(10, 1)),
            Row("考勤组6", Office9, D(10, 1)),
        });

        var plan = Plan(mappings, D(9, 1), [],
            Span("考勤组3", D(9, 1), D(9, 30)),
            Span("考勤组6", D(10, 7), D(10, 31)));

        plan.ShouldBe(new[]
        {
            new AssignmentSegment(null, Machining, D(9, 1), D(10, 6)),
            new AssignmentSegment(null, Office9, D(10, 7), null),
        });
    }

    [Fact]
    public void Planner_open_tail_ends_when_mapping_expires()
    {
        var mappings = new RuleGroupMappingSet(new[] { Row("考勤组6", Office9, D(10, 1), D(11, 30)) });

        var plan = Plan(mappings, D(10, 1), [], Span("考勤组6（职能考勤9点）", D(10, 1), D(11, 10)));

        plan.ShouldBe(new[] { new AssignmentSegment(null, Office9, D(10, 1), D(11, 30)) });
    }

    [Fact]
    public void Planner_ignored_rule_leaves_gap()
    {
        var plan = Plan(Mappings(), D(10, 1), [],
            Span("考勤组3（一车间考勤）", D(10, 1), D(10, 14)),
            Span("测试", D(10, 15), D(10, 15)),
            Span("考勤组3（一车间考勤）", D(10, 16), D(10, 31)));

        plan.ShouldBe(new[]
        {
            new AssignmentSegment(null, Machining, D(10, 1), D(10, 14)),
            new AssignmentSegment(null, Machining, D(10, 16), null),
        });
    }

    [Fact]
    public void Planner_keeps_segments_before_rewriteFrom()
    {
        // 10 月已封账：观测改成 10/21 起考勤组7，10 月的分配也不动，只从 11/1 起按新观测
        var early = Existing(Machining, D(10, 1), D(10, 4));
        var open = Existing(Office9, D(10, 5), null);

        var plan = Plan(Mappings(), D(11, 1), [early, open],
            Span("考勤组3（一车间考勤）", D(10, 1), D(10, 3)),
            Span("考勤组6（职能考勤9点）", D(10, 5), D(10, 20)),
            Span("考勤组7（职能考勤8点）", D(10, 21), D(11, 15)));

        plan.ShouldBe(new[]
        {
            new AssignmentSegment(early.Id, Machining, D(10, 1), D(10, 4)),
            new AssignmentSegment(open.Id, Office9, D(10, 5), D(10, 31)),
            new AssignmentSegment(null, Office8, D(11, 1), null),
        });
    }

    [Fact]
    public void Planner_without_spans_drops_everything_from_rewriteFrom()
    {
        // 回滚撤掉了全部观测：rewriteFrom 起不再有企微规则分配，跨过它的段在前一天截断
        var open = Existing(Office9, D(10, 5), D(11, 30));
        var later = Existing(Machining, D(12, 1), null);

        var plan = Plan(Mappings(), D(11, 1), [open, later]);

        plan.ShouldBe(new[] { new AssignmentSegment(open.Id, Office9, D(10, 5), D(10, 31)) });
    }
}

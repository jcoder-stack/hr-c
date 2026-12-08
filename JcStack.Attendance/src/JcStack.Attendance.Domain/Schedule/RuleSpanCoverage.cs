using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Schedule;

/// <summary>一段日子按哪条企微规则算；<see cref="To"/> 为空表示一直延续。</summary>
public readonly record struct RuleCoverage(string RuleName, DateOnly From, DateOnly? To)
{
    public bool Overlaps(DateOnly from, DateOnly to) => From <= to && (To ?? DateOnly.MaxValue) >= from;
}

/// <summary>未登记对应的规则名在一段日期里涉及多少人、最早从哪天起。</summary>
public sealed record UnregisteredRuleName(string RuleName, string Key, int EmployeeCount, DateOnly FirstDate);

/// <summary>一人的规则段铺到日子上：两段之间没有观测的日子由前一段延续到后一段开始，最后一段向后开放，排班提前生成的未来日子沿用最近一次观测。</summary>
public static class RuleSpanCoverage
{
    /// <summary>
    /// 延续的是规则名，名字的含义由对应表按天决定。后一段是另一条规则（去括号后不同名）、而前一段的名字在空档里换了登记时，
    /// 没有观测能证明这个人跟着名字换了组：延续停在换登记的前一天，其余空档不归任何规则。
    /// 后一段同名时照常延续——后一头的观测就是证明。企微规则分配起始日（<see cref="RuleGroupMappingSet.WeComRuleFrom"/>）之前的日子不算企微规则的日子，段在这天截头。
    /// </summary>
    public static IReadOnlyList<RuleCoverage> Of(IEnumerable<EmployeeRuleSpan> spans, RuleGroupMappingSet mappings)
        => Cover(spans, (span, next) => CarryEnd(span, next, mappings), mappings.WeComRuleFrom);

    /// <summary>不看对应表、一律延续到后一段开始。只用于圈出登记变化可能波及的人：按新登记截断后再圈，会漏掉刚好被截掉的人。</summary>
    public static IReadOnlyList<RuleCoverage> UpToNextSpan(IEnumerable<EmployeeRuleSpan> spans)
        => Cover(spans, (_, next) => next.DateFrom.AddDays(-1), null);

    private static IReadOnlyList<RuleCoverage> Cover(IEnumerable<EmployeeRuleSpan> spans, Func<EmployeeRuleSpan, EmployeeRuleSpan, DateOnly> carryEnd, DateOnly? from)
    {
        var sorted = spans.OrderBy(s => s.DateFrom).ToList();
        return sorted.Select((s, i) => new RuleCoverage(s.RuleName, s.DateFrom, i + 1 < sorted.Count ? carryEnd(s, sorted[i + 1]) : null))
            .Select(c => from is { } start && c.From < start ? c with { From = start } : c)
            .Where(c => c.To == null || c.To >= c.From)
            .ToList();
    }

    private static DateOnly CarryEnd(EmployeeRuleSpan span, EmployeeRuleSpan next, RuleGroupMappingSet mappings)
    {
        var gapEnd = next.DateFrom.AddDays(-1);
        if (string.Equals(RuleNameKey.Normalize(span.RuleName), RuleNameKey.Normalize(next.RuleName), StringComparison.OrdinalIgnoreCase))
            return gapEnd;

        // 比解析结果而不是只看变化日：旧登记失效、当天又登记到同一个组，含义没变
        var observed = mappings.Resolve(span.RuleName, span.DateTo);
        var changed = mappings.ChangeDates(span.RuleName)
            .Where(d => d > span.DateTo && d <= gapEnd)
            .Cast<DateOnly?>()
            .FirstOrDefault(d => mappings.Resolve(span.RuleName, d!.Value) != observed);
        return changed?.AddDays(-1) ?? gapEnd;
    }

    /// <summary>[<paramref name="from"/>, <paramref name="to"/>] 内按对应表解析为「未登记」的规则名；登记为忽略的不算，那是 HR 有意为之。</summary>
    public static IReadOnlyList<UnregisteredRuleName> Unregistered(IEnumerable<EmployeeRuleSpan> spans, RuleGroupMappingSet mappings, DateOnly from, DateOnly to)
    {
        var hits = new List<(string RuleName, Guid EmployeeId, DateOnly Date)>();
        foreach (var employee in spans.GroupBy(s => s.EmployeeId))
        {
            foreach (var piece in Of(employee, mappings).Where(c => c.Overlaps(from, to)))
            {
                var pieceFrom = piece.From > from ? piece.From : from;
                var pieceTo = piece.To is { } end && end < to ? end : to;
                var starts = mappings.ChangeDates(piece.RuleName).Where(d => d > pieceFrom && d <= pieceTo).Prepend(pieceFrom);
                var first = starts.Cast<DateOnly?>().FirstOrDefault(d => mappings.Resolve(piece.RuleName, d!.Value).Outcome == MappingOutcome.Unregistered);
                if (first is { } date) hits.Add((piece.RuleName, employee.Key, date));
            }
        }

        return hits.GroupBy(h => h.RuleName)
            .Select(g => new UnregisteredRuleName(g.Key, RuleNameKey.Normalize(g.Key), g.Select(h => h.EmployeeId).Distinct().Count(), g.Min(h => h.Date)))
            .OrderBy(r => r.FirstDate).ThenBy(r => r.RuleName, StringComparer.Ordinal)
            .ToList();
    }
}

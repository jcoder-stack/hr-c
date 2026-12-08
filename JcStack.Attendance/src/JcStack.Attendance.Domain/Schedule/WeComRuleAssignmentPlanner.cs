using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Schedule;

/// <summary>一人的企微规则分配：每天的组 = 当天企微所属规则经当天有效的规则对应表解析出的组。</summary>
public static class WeComRuleAssignmentPlanner
{
    /// <summary>
    /// 从 <paramref name="rewriteFrom"/> 起按规则段重写，之前的分配原样保留（跨过它的在前一天截断），封账日期因此不受影响。
    /// 规则段怎样铺到日子上见 <see cref="RuleSpanCoverage.Of"/>。
    /// 第一段之前、延续停下后的空档、以及对应表里未登记或登记为忽略的日子不生成，落到下一级来源，不替业务方猜一个组。
    /// </summary>
    public static IReadOnlyList<AssignmentSegment> Plan(IReadOnlyList<EmployeeAssignment> existing, IReadOnlyList<EmployeeRuleSpan> spans,
        RuleGroupMappingSet mappings, DateOnly rewriteFrom)
    {
        var own = existing.Where(a => a.Source == AssignmentSource.WeComRule).OrderBy(a => a.EffectiveDate).ToList();
        var kept = own.Where(a => a.EffectiveDate < rewriteFrom)
            .Select(a => new AssignmentSegment(a.Id, a.AttendanceGroupId, a.EffectiveDate,
                a.ExpiryDate is { } expiry && expiry < rewriteFrom ? expiry : rewriteFrom.AddDays(-1)))
            .ToList();
        var desired = Desired(spans, mappings, rewriteFrom);

        // 封账前最后一段与重写的第一段同组时接成一段，改原行的失效日，不新建一行
        if (kept.Count > 0 && desired.Count > 0 && kept[^1] is { } last && last.To == rewriteFrom.AddDays(-1)
            && desired[0].From == rewriteFrom && desired[0].GroupId == last.GroupId)
        {
            kept[^1] = last with { To = desired[0].To };
            desired.RemoveAt(0);
        }

        // 起点与组都没变的段沿用原行，只改失效日，既避免每次重生成都换一批 Id，也保证更新只会是纯缩小或纯扩大
        var pool = own.Where(a => a.EffectiveDate >= rewriteFrom).ToList();
        var reused = desired.Select(s =>
        {
            var match = pool.FirstOrDefault(a => a.AttendanceGroupId == s.GroupId && a.EffectiveDate == s.From);
            if (match == null) return s;
            pool.Remove(match);
            return s with { AssignmentId = match.Id };
        });
        return kept.Concat(reused).ToList();
    }

    private static List<AssignmentSegment> Desired(IReadOnlyList<EmployeeRuleSpan> spans, RuleGroupMappingSet mappings, DateOnly rewriteFrom)
    {
        var pieces = new List<AssignmentSegment>();
        foreach (var span in RuleSpanCoverage.Of(spans, mappings))
        {
            var to = span.To;
            var from = span.From > rewriteFrom ? span.From : rewriteFrom;
            if (to < from) continue;

            // 对应表在段内换了登记（新登记、失效、换组）就在那天切开，各段按自己那天的登记解析
            var starts = mappings.ChangeDates(span.RuleName).Where(d => d > from && (to == null || d <= to)).Prepend(from).ToList();
            for (var j = 0; j < starts.Count; j++)
            {
                var pieceTo = j + 1 < starts.Count ? starts[j + 1].AddDays(-1) : to;
                var resolved = mappings.Resolve(span.RuleName, starts[j]);
                if (resolved is { Outcome: MappingOutcome.Mapped, GroupId: { } groupId })
                    pieces.Add(new AssignmentSegment(null, groupId, starts[j], pieceTo));
            }
        }
        return AssignmentSegments.Merge(pieces);
    }
}

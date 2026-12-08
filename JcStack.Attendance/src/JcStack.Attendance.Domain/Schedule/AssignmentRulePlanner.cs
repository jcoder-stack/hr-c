using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Schedule;

/// <summary>把一条规则与现状算成一份变更计划。纯函数：取数由调用方完成，预览与执行共用同一套判定，
/// 否则「预览说会发生什么」与「执行真正做了什么」迟早会走散。</summary>
public static class AssignmentRulePlanner
{
    /// <summary>规则只覆盖在职且不在排除名单里的人。</summary>
    public static bool IsMember(AssignmentRule rule, Employee employee)
        => employee.Status == EmployeeStatus.Active && !rule.ExcludedEmployeeIds.Contains(employee.Id);

    /// <param name="scopeEmployees">规则部门范围内的员工，未按在职与排除名单筛选——存量分配要靠他们区分「离职」「被排除」「调离」。</param>
    /// <param name="existing">本规则名下的全部分配。</param>
    /// <param name="othersByEmployee">同期其它规则给这些员工开着的分配。</param>
    /// <param name="otherIsMoreSpecificAndCovers">其它规则的这条存量分配是否压过本规则；为真则本规则让位、不接手。能在成员层面裁决的让位走 <paramref name="cutoffOf"/>。</param>
    /// <param name="cutoffOf">该员工从哪天起不再归本规则管、以及原因（让位或冲突）。这一天之前本规则照常管他（含改组），分配关到前一天，
    /// 只有将来才冲突的人已在本组的分配原样保留。
    /// 从对账起点起就不归本规则管时：让位的人当非成员，存量分配按「改由别的规则管」关掉；冲突的人整个跳过，既不新建也不撤销存量——
    /// 冲突是配置错误，在改对之前翻动他们的存量分配只会让问题更难看清。恰好今天起不归本规则管的人，
    /// 回填空档仍由本规则补上、止于昨天。</param>
    /// <param name="backfillOf">该员工今天之前可以回填的空档，按日期升序、都止于昨天或更早：调用方已避开封账周期、已有分配、
    /// 归别的规则管或冲突的日子；为空不回填、从 today 起建。每段一条分配，止于昨天的最后一段与今天起的分配连成一条。
    /// 只改新建分配，撤销与截断仍按 today——拿过去的日子重放整次对账会把改组的切分日也挪回去，改写历史。</param>
    public static ExpansionPlan Plan(AssignmentRule rule, DateOnly today, IReadOnlyList<Employee> scopeEmployees,
        IReadOnlyList<EmployeeAssignment> existing, ILookup<Guid, EmployeeAssignment> othersByEmployee,
        Func<EmployeeAssignment, bool> otherIsMoreSpecificAndCovers,
        Func<Guid, MembershipCutoff?>? cutoffOf = null, Func<Guid, IReadOnlyList<BackfillSpan>>? backfillOf = null)
    {
        cutoffOf ??= _ => null;
        backfillOf ??= _ => Array.Empty<BackfillSpan>();
        var defaultStart = today > rule.EffectiveDate ? today : rule.EffectiveDate;
        // 规则失效日已经过去时只把存量分配关到昨天：对账不改写过去
        var expiryTarget = rule.ExpiryDate is { } expiry && expiry < today ? today.AddDays(-1) : rule.ExpiryDate;
        MembershipCutoff? CutNow(Guid id) => cutoffOf(id) is { } c && c.From <= defaultStart ? c : null;
        var members = scopeEmployees.Where(e => IsMember(rule, e) && CutNow(e.Id) is not { IsConflict: false }).ToList();
        var changes = new List<PlannedChange>();

        foreach (var employee in members)
        {
            if (CutNow(employee.Id) != null) continue;
            var mine = existing.Where(a => a.EmployeeId == employee.Id).ToList();
            var cutoff = cutoffOf(employee.Id);
            // 冲突将来才开始：冲突前本规则仍管他，改组照常生效、新分配管到冲突前一天；
            // 已在本组的分配原样留着等人来处理，不因冲突提前截断
            var keepHeld = cutoff is { IsConflict: true };
            var until = Earlier(expiryTarget, cutoff?.From.AddDays(-1));
            var untilReason = cutoff != null && until == cutoff.From.AddDays(-1) ? ChangeReason.YieldedToHigherPriority : ChangeReason.ExpiryChanged;
            var needsCreate = true;

            foreach (var own in mine.Where(a => a.Overlaps(today, null)))
            {
                if (own.AttendanceGroupId != rule.AttendanceGroupId)
                {
                    changes.Add(Revoke(own, today, rule.AttendanceGroupId, ChangeReason.GroupChanged));
                    continue;
                }
                needsCreate = false;
                if (keepHeld) continue;
                if (until.HasValue && until < own.EffectiveDate)
                {
                    // 尚未生效又整段落在目标失效日之后，整条撤掉
                    changes.Add(new PlannedChange(employee.Id, PlannedChangeKind.Delete, own.Id, own.AttendanceGroupId, null, own.EffectiveDate, own.ExpiryDate, untilReason));
                    continue;
                }
                if (own.ExpiryDate == until) continue;
                changes.Add(new PlannedChange(employee.Id, PlannedChangeKind.UpdateExpiry, own.Id, own.AttendanceGroupId, own.AttendanceGroupId, own.EffectiveDate, until, untilReason));
            }

            if (!needsCreate) continue;
            if (rule.ExpiryDate.HasValue && rule.ExpiryDate < today) continue;   // 规则已过期，只对齐存量，不再长出新分配

            var yield = false;
            // 从截止日起才开始的分配属于截止日后管他的那条规则，不归本规则接手
            foreach (var other in othersByEmployee[employee.Id].Where(o => cutoff == null || o.EffectiveDate < cutoff.From))
            {
                if (otherIsMoreSpecificAndCovers(other)) { yield = true; break; }
                changes.Add(Revoke(other, defaultStart, rule.AttendanceGroupId, ChangeReason.ReplacedByThisRule));
            }
            if (yield) continue;

            var spans = Clip(employee, rule, backfillOf(employee.Id));
            // 第一次入职前的日子一律不分配；离职空档由 IsActiveOn 排除
            var start = Later(defaultStart, employee.FirstHireDate)!.Value;
            if (start == today && spans.Count > 0 && spans[^1].To == today.AddDays(-1))
            {
                start = spans[^1].From;
                spans.RemoveAt(spans.Count - 1);
            }
            changes.AddRange(spans.Select(span => Backfill(employee, rule, span)));
            if (until.HasValue && start > until) continue;
            changes.Add(new PlannedChange(employee.Id, PlannedChangeKind.Create, null, null, rule.AttendanceGroupId, start, until, ChangeReason.Joined));
        }

        // 今天就被裁掉的人上面整个跳过了，但今天之前的空档还归本规则，由它补上；今天起生效的那条规则回填不到自己生效日之前
        if (rule.ExpiryDate is not { } ruleExpiry || ruleExpiry >= today)
            foreach (var employee in scopeEmployees.Where(e => IsMember(rule, e) && cutoffOf(e.Id)?.From == today))
                changes.AddRange(Clip(employee, rule, backfillOf(employee.Id)).Select(span => Backfill(employee, rule, span)));

        var memberIds = members.Select(m => m.Id).ToHashSet();
        var byId = scopeEmployees.ToDictionary(e => e.Id);
        foreach (var stale in existing.Where(a => a.Overlaps(today, null) && !memberIds.Contains(a.EmployeeId) && CutNow(a.EmployeeId) is not { IsConflict: true }))
            changes.Add(Revoke(stale, today, null, CutNow(stale.EmployeeId) != null
                ? ChangeReason.YieldedToHigherPriority
                : StaleReason(rule, byId.GetValueOrDefault(stale.EmployeeId))));

        return new ExpansionPlan(rule.Id, changes);
    }

    /// <summary>空档不早于规则生效日与第一次入职日，裁掉后为空的段丢弃。</summary>
    private static List<BackfillSpan> Clip(Employee employee, AssignmentRule rule, IReadOnlyList<BackfillSpan> spans)
        => spans.Select(span => span with { From = Later(Later(span.From, rule.EffectiveDate), employee.FirstHireDate)!.Value })
            .Where(span => span.From <= span.To)
            .ToList();

    private static PlannedChange Backfill(Employee employee, AssignmentRule rule, BackfillSpan span)
        => new(employee.Id, PlannedChangeKind.Create, null, null, rule.AttendanceGroupId, span.From, span.To, ChangeReason.Joined);

    private static DateOnly? Earlier(DateOnly? a, DateOnly? b)
        => a is { } x && b is { } y ? (x < y ? x : y) : a ?? b;

    private static DateOnly? Later(DateOnly? a, DateOnly? b)
        => a is { } x && b is { } y ? (x > y ? x : y) : a ?? b;

    /// <summary>撤销这条规则名下今天及以后的全部分配，供删除规则前预览与执行。</summary>
    public static ExpansionPlan PlanRemoval(AssignmentRule rule, DateOnly today, IReadOnlyList<EmployeeAssignment> existing)
        => new(rule.Id, existing.Where(a => a.Overlaps(today, null))
            .Select(a => Revoke(a, today, null, ChangeReason.RuleDeleted)).ToList());

    private static ChangeReason StaleReason(AssignmentRule rule, Employee? employee)
    {
        if (employee == null) return ChangeReason.NoLongerMember;
        if (employee.Status != EmployeeStatus.Active) return ChangeReason.Left;
        return rule.ExcludedEmployeeIds.Contains(employee.Id) ? ChangeReason.Excluded : ChangeReason.NoLongerMember;
    }

    /// <summary>尚未生效的分配整条删除，已生效的关闭到 from 前一天保留历史。</summary>
    private static PlannedChange Revoke(EmployeeAssignment assignment, DateOnly from, Guid? toGroupId, ChangeReason reason)
        => assignment.EffectiveDate >= from
            ? new PlannedChange(assignment.EmployeeId, PlannedChangeKind.Delete, assignment.Id, assignment.AttendanceGroupId, toGroupId, assignment.EffectiveDate, assignment.ExpiryDate, reason)
            : new PlannedChange(assignment.EmployeeId, PlannedChangeKind.Close, assignment.Id, assignment.AttendanceGroupId, toGroupId, assignment.EffectiveDate, from.AddDays(-1), reason);
}

/// <summary>今天之前一段可以回填的连续日子，首尾都含。</summary>
public sealed record BackfillSpan(DateOnly From, DateOnly To);

/// <summary>员工从 <paramref name="From"/> 起不再归某条规则管：<paramref name="IsConflict"/> 为真是因为裁不出胜负，否则是让位给另一条规则。</summary>
public sealed record MembershipCutoff(DateOnly From, bool IsConflict);

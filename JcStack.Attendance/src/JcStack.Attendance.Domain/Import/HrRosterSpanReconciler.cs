using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Import;

public enum RosterSpanMatch { Rehire, SameSpan, SameSpanAfterLeave, Conflict }

public sealed record RosterSpanDecision(RosterSpanMatch Match, bool KeepSystemHireDate = false, bool KeepInferredLeave = false);

/// <param name="UncoveredDays">本月里花名册说在职、系统却记为不在职的日子；非空即要提示「与系统任职记录不一致」。</param>
public sealed record OlderMonthPlan(IReadOnlyList<RosterSpan> EarlierSpans, DateOnly? FillHireDate, DateOnly? FillLeaveDate, IReadOnlyList<DateOnly> UncoveredDays);

/// <summary>花名册上这个人的区间与系统里的区间怎么对上。最新月份以花名册为准改写；补导更早月份只补不改。</summary>
public static class HrRosterSpanReconciler
{
    /// <summary>去掉花名册开头那些系统里已经记成「之前某一段」的段（按入职日期认），剩下的才需要和系统最后一段比。
    /// 不去掉的话，同一份「先离职再返聘」的花名册导第二次，会拿旧的那段去比新的那段，判成日期矛盾。
    /// 花名册最后一段总要留下来比：HR 沿用原入职日期、没登记返聘时，它的入职日期正好落在系统之前那段上，要按「保留返聘日期」处理，不能当成已记录跳过。</summary>
    public static IReadOnlyList<RosterSpan> Unrecorded(IReadOnlyList<EmploymentSpan> system, IReadOnlyList<RosterSpan> roster)
    {
        var recorded = roster.Take(roster.Count - 1).TakeWhile(r => system.Take(system.Count - 1).Any(s => s.HireDate == r.HireDate)).Count();
        return roster.Skip(recorded).ToList();
    }

    /// <summary>用花名册第一段对系统最后一段 [S, E]，按顺序取第一条成立的：E 之后入职是返聘；E 为空或不早于月初是同一段；
    /// E 早于月初而入职日期等于 S 是同一段（离职被撤销或登记错）；其余日期矛盾。S 为空视为与花名册入职日期相等。</summary>
    public static RosterSpanDecision Decide(IReadOnlyList<EmploymentSpan> system, RosterSpan first, DateOnly monthStart)
    {
        var last = system[^1];
        if (last.LeaveDate is { } e && first.HireDate > e) return new(RosterSpanMatch.Rehire);
        if (last.LeaveDate is null || last.LeaveDate >= monthStart)
        {
            var keep = system.Count > 1 && system[^2].LeaveDate is { } previousLeave && first.HireDate <= previousLeave;
            // 保留了返聘日期，花名册的离职日期却早于它：这一段既不能按花名册开始、也不能按花名册结束
            if (keep && first.LeaveDate is { } l && last.HireDate is { } s && l < s) return new(RosterSpanMatch.Conflict);
            return new(RosterSpanMatch.SameSpan, keep);
        }
        return last.HireDate is null || last.HireDate == first.HireDate ? new(RosterSpanMatch.SameSpanAfterLeave) : new(RosterSpanMatch.Conflict);
    }

    /// <summary>推断的离职日期不作数：当前段按未结束比对，花名册入职日期晚于它才是返聘。
    /// 花名册没写离职日期时，只有晚于账号消失月份的花名册才说明人还在，同月及更早的名单可能是他离开前列的。</summary>
    public static RosterSpanDecision Decide(Employee employee, RosterSpan first, DateOnly monthStart)
    {
        if (!employee.IsLeaveInferred || first.HireDate > employee.LeaveDate) return Decide(employee.Employments, first, monthStart);
        var gone = employee.WeComGoneOn!.Value;
        var keep = first.LeaveDate == null && monthStart <= new DateOnly(gone.Year, gone.Month, 1);
        return Decide(WithOpenEnd(employee.Employments), first, monthStart) with { KeepInferredLeave = keep };
    }

    private static IReadOnlyList<EmploymentSpan> WithOpenEnd(IReadOnlyList<EmploymentSpan> spans)
        => spans.SkipLast(1).Append(new EmploymentSpan(spans[^1].HireDate, null)).ToList();

    public static void Apply(Employee employee, RosterSpanDecision decision, IReadOnlyList<RosterSpan> spans)
    {
        var first = spans[0];
        switch (decision.Match)
        {
            case RosterSpanMatch.Rehire:
                employee.Rehire(first.HireDate);
                if (first.LeaveDate is { } rehireLeave) employee.Terminate(rehireLeave);
                break;
            case RosterSpanMatch.SameSpan:
            case RosterSpanMatch.SameSpanAfterLeave:
                if (!decision.KeepSystemHireDate) employee.CorrectHireDate(first.HireDate);
                if (first.LeaveDate is { } leave) employee.Terminate(leave);
                else if (!decision.KeepInferredLeave && (employee.Status != EmployeeStatus.Active || employee.LeaveDate != null)) employee.ReopenEmployment();
                break;
            default:
                throw new InvalidOperationException($"不能应用 {decision.Match}");
        }
        foreach (var span in spans.Skip(1))
        {
            employee.Rehire(span.HireDate);
            if (span.LeaveDate is { } later) employee.Terminate(later);
        }
    }

    /// <summary>补导更早月份：推断的离职日期可以被那个月写明的离职日期覆盖。</summary>
    public static OlderMonthPlan PlanOlderMonth(Employee employee, IReadOnlyList<RosterSpan> roster, bool onLatestRoster, DateOnly monthStart)
    {
        if (!employee.IsLeaveInferred) return PlanOlderMonth(employee.Employments, roster, onLatestRoster, monthStart);
        var plan = PlanOlderMonth(WithOpenEnd(employee.Employments), roster, onLatestRoster, monthStart);
        return plan.FillHireDate > employee.LeaveDate ? plan with { FillHireDate = null } : plan;
    }

    // EarlierSpans 非空时系统已有不止一段，FillHireDate 只在系统只有一段时才有值，两者互斥
    public static OlderMonthPlan PlanOlderMonth(IReadOnlyList<EmploymentSpan> system, IReadOnlyList<RosterSpan> roster, bool onLatestRoster, DateOnly monthStart)
    {
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var preview = system.ToList();

        // 从后往前补：每补一段，下一段要比的「第一段入职日期」就是刚补上的那段
        var earlier = new List<RosterSpan>();
        foreach (var span in roster.Reverse())
            if (span.LeaveDate is { } l && preview[0].HireDate is { } firstHire && l < firstHire)
            {
                earlier.Insert(0, span);
                preview.Insert(0, new EmploymentSpan(span.HireDate, l));
            }

        DateOnly? fillHire = null;
        if (preview.Count == 1 && preview[0].HireDate == null && roster[0].HireDate <= (preview[0].LeaveDate ?? DateOnly.MaxValue))
        {
            fillHire = roster[0].HireDate;
            preview[0] = new EmploymentSpan(fillHire, preview[0].LeaveDate);
        }

        DateOnly? fillLeave = null;
        // 最新花名册仍列为在职的人，旧表上的离职记录属于上一段任职，不补
        if (!onLatestRoster && preview[^1].LeaveDate == null && roster[^1].LeaveDate is { } rowLeave
            && (preview[^1].HireDate == null || preview[^1].HireDate <= rowLeave))
        {
            fillLeave = rowLeave;
            preview[^1] = new EmploymentSpan(preview[^1].HireDate, rowLeave);
        }

        var uncovered = new List<DateOnly>();
        foreach (var span in roster)
            for (var d = span.HireDate > monthStart ? span.HireDate : monthStart; d <= monthEnd && (span.LeaveDate == null || d <= span.LeaveDate); d = d.AddDays(1))
                if (!preview.Any(s => s.Covers(d))) uncovered.Add(d);

        return new OlderMonthPlan(earlier, fillHire, fillLeave, uncovered);
    }

    public static void ApplyOlderMonth(Employee employee, OlderMonthPlan plan)
    {
        foreach (var span in plan.EarlierSpans.Reverse()) employee.AddEarlierSpan(span.HireDate, span.LeaveDate!.Value);
        if (plan.FillHireDate is { } hire) employee.CorrectHireDate(hire);
        if (plan.FillLeaveDate is { } leave) employee.Terminate(leave);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace JcStack.Attendance.Schedule;

/// <summary>系统生成的某一来源分配里的一段；<see cref="AssignmentId"/> 为空表示要新建的行。</summary>
public sealed record AssignmentSegment(Guid? AssignmentId, Guid GroupId, DateOnly From, DateOnly? To);

public enum AssignmentChangeKind { Create, Update, Delete }

public sealed record AssignmentSegmentChange(AssignmentChangeKind Kind, Guid? AssignmentId, Guid GroupId, DateOnly From, DateOnly? To);

/// <summary>花名册与企微规则两种系统生成的分配共用的比对与落库：规划器给出期望的段，这里算出改动并按约束允许的顺序写库。</summary>
public static class AssignmentSegments
{
    /// <summary>按起点排好序的段里，首尾相接且同组的合成一段，保留前一段的行 Id（前一段是新段时取后一段的）。</summary>
    public static List<AssignmentSegment> Merge(IReadOnlyList<AssignmentSegment> sorted)
    {
        var merged = new List<AssignmentSegment>();
        foreach (var s in sorted)
        {
            if (merged.Count > 0 && merged[^1] is { } prev && prev.GroupId == s.GroupId && prev.To is { } prevTo && prevTo.AddDays(1) == s.From)
            {
                merged[^1] = new AssignmentSegment(prev.AssignmentId ?? s.AssignmentId, prev.GroupId, prev.From, s.To);
                continue;
            }
            merged.Add(s);
        }
        return merged;
    }

    public static IReadOnlyList<AssignmentSegmentChange> Diff(IReadOnlyList<AssignmentSegment> existing, IReadOnlyList<AssignmentSegment> desired)
    {
        var changes = new List<AssignmentSegmentChange>();
        var kept = desired.Where(d => d.AssignmentId != null).ToDictionary(d => d.AssignmentId!.Value);
        foreach (var e in existing)
        {
            if (!kept.TryGetValue(e.AssignmentId!.Value, out var d))
                changes.Add(new AssignmentSegmentChange(AssignmentChangeKind.Delete, e.AssignmentId, e.GroupId, e.From, e.To));
            else if (d.From != e.From || d.To != e.To)
                changes.Add(new AssignmentSegmentChange(AssignmentChangeKind.Update, d.AssignmentId, d.GroupId, d.From, d.To));
        }
        foreach (var d in desired.Where(d => d.AssignmentId == null))
            changes.Add(new AssignmentSegmentChange(AssignmentChangeKind.Create, null, d.GroupId, d.From, d.To));
        return changes;
    }

    /// <summary>
    /// 删、改、建三段落库，且每一步都立刻落库：同一员工同来源的区间上有个不可延迟的 EXCLUDE 约束，
    /// 一次 SaveChanges 内的多条 UPDATE 按主键顺序执行、不按业务上的先后，中途任意时刻出现两条重叠区间都会被拒；
    /// 缩小区间的更新不会新增重叠面，先做；扩大区间的更新可能吃进刚被缩小让出的地方，必须等缩小落地后再做。
    /// 规划器只会产出纯缩小或纯扩大的更新。
    /// </summary>
    public static async Task ApplyAsync(IEmployeeAssignmentRepository repo, IReadOnlyList<AssignmentSegmentChange> changes,
        IReadOnlyDictionary<Guid, EmployeeAssignment> rows, Func<AssignmentSegmentChange, EmployeeAssignment> create)
    {
        foreach (var c in changes.Where(c => c.Kind == AssignmentChangeKind.Delete))
            await repo.DeleteAsync(rows[c.AssignmentId!.Value], autoSave: true);
        var (shrinks, extends) = OrderForApply(changes, rows);
        foreach (var c in shrinks)
            await repo.UpdateAsync(rows[c.AssignmentId!.Value].SetPeriod(c.From, c.To), autoSave: true);
        foreach (var c in extends)
            await repo.UpdateAsync(rows[c.AssignmentId!.Value].SetPeriod(c.From, c.To), autoSave: true);
        foreach (var c in changes.Where(c => c.Kind == AssignmentChangeKind.Create))
            await repo.InsertAsync(create(c));
    }

    private static (List<AssignmentSegmentChange> Shrinks, List<AssignmentSegmentChange> Extends) OrderForApply(
        IReadOnlyList<AssignmentSegmentChange> changes, IReadOnlyDictionary<Guid, EmployeeAssignment> rows)
    {
        var shrinks = new List<AssignmentSegmentChange>();
        var extends = new List<AssignmentSegmentChange>();
        foreach (var c in changes.Where(c => c.Kind == AssignmentChangeKind.Update))
        {
            var old = rows[c.AssignmentId!.Value];
            var isShrink = c.From >= old.EffectiveDate && (c.To ?? DateOnly.MaxValue) <= (old.ExpiryDate ?? DateOnly.MaxValue);
            (isShrink ? shrinks : extends).Add(c);
        }
        return (shrinks, extends);
    }
}

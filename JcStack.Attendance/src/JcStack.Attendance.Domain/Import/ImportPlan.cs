using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Import;

/// <summary>Plan 阶段只读：新实体放 ToInsert，对已跟踪实体的改动包成 Mutations 延后到 Apply，dryRun 因此不会污染 UoW。</summary>
public class ImportPlan<TEntity>
{
    public List<ImportOutcome> Outcomes { get; } = new();
    public List<TEntity> ToInsert { get; } = new();
    public List<TEntity> ToUpdate { get; } = new();
    public List<Action> Mutations { get; } = new();
    public DateOnly? DataFrom { get; set; }
    public DateOnly? DataTo { get; set; }
    /// <summary>本批真正影响核算的单各自的日期区间；驳回、审批中的新单和只改文字的单不在其中。</summary>
    public List<(DateOnly From, DateOnly To)> AffectedRanges { get; } = new();

    public int Count(ImportAction action) => Outcomes.Count(o => o.Action == action);

    public void TrackRange(DateOnly from, DateOnly to)
    {
        TrackDate(from);
        TrackDate(to);
        AffectedRanges.Add((from, to));
    }

    public void TrackDate(DateOnly date)
    {
        if (DataFrom == null || date < DataFrom) DataFrom = date;
        if (DataTo == null || date > DataTo) DataTo = date;
    }
}

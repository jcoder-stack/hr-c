using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Schedule;

/// <summary>规则对账的结果：新增、调整（失效日跟随）、关闭三类分配的条数与受影响员工，以及执行过的计划。
/// <paramref name="EarliestEffectiveDate"/> 是新增或调整的分配里最早的生效日，可能早于今天（新人回填到入职日），重排要从这天算起。</summary>
public sealed record ExpansionOutcome(int Created, int Updated, int Closed, IReadOnlyList<Guid> AffectedEmployeeIds,
    DateOnly? EarliestEffectiveDate = null, IReadOnlyList<PlannedChange>? Changes = null)
{
    public static readonly ExpansionOutcome Empty = new(0, 0, 0, Array.Empty<Guid>(), null, Array.Empty<PlannedChange>());

    public ExpansionOutcome Merge(ExpansionOutcome other)
        => new(Created + other.Created, Updated + other.Updated, Closed + other.Closed,
            AffectedEmployeeIds.Concat(other.AffectedEmployeeIds).Distinct().ToList(),
            EarlierOrNull(EarliestEffectiveDate, other.EarliestEffectiveDate),
            ChangesOrEmpty.Concat(other.ChangesOrEmpty).ToList());

    private IReadOnlyList<PlannedChange> ChangesOrEmpty => Changes ?? Array.Empty<PlannedChange>();

    private static DateOnly? EarlierOrNull(DateOnly? left, DateOnly? right)
        => left is { } l && right is { } r ? (l <= r ? l : r) : left ?? right;

    public static ExpansionOutcome operator +(ExpansionOutcome left, ExpansionOutcome right) => left.Merge(right);
}

using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Settlement;

/// <summary>月报列表的筛选条件。</summary>
public sealed record PeriodSummaryQuery
{
    public required Guid PeriodId { get; init; }
    /// <summary>周期区间。汇总行上没有日期，按未复核筛选时要回到异常日上判定，所以得带上。</summary>
    public required DateOnly From { get; init; }
    public required DateOnly To { get; init; }
    /// <summary>null 表示不限员工；空集合表示筛选没命中任何人，结果应为空。</summary>
    public IReadOnlyCollection<Guid>? EmployeeIds { get; init; }
    /// <summary>只留异常日大于 0 的人。</summary>
    public bool OnlyWithIssues { get; init; }
    /// <summary>只留在周期内还有未复核异常日的人；复核口径与异常清单同出一处。</summary>
    public bool OnlyUnreviewed { get; init; }
}

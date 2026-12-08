using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Calculation;

/// <summary>异常日查询的筛选条件，按日与按人两个视图共用。</summary>
public sealed record IssueQuery
{
    public required DateOnly From { get; init; }
    public required DateOnly To { get; init; }
    /// <summary>命中其中任一组即算；null 表示不按考勤组筛。</summary>
    public IReadOnlyCollection<Guid>? AttendanceGroupIds { get; init; }
    /// <summary>null 表示不限员工；空集合表示筛选没命中任何人，结果应为空。</summary>
    public IReadOnlyCollection<Guid>? EmployeeIds { get; init; }
    /// <summary>命中其中任一位即算；null 或 <see cref="AttendanceIssueFlags.None"/> 表示不按类型筛。</summary>
    public AttendanceIssueFlags? IssueTypes { get; init; }
}

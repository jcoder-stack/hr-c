using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp.Domain.Values;

namespace JcStack.Attendance.Directory;

/// <summary>一段任职。入职日期为空只出现在第一段（历史数据未登记），离职日期为空只出现在最后一段（仍在职）。</summary>
public class EmploymentSpan : ValueObject
{
    public virtual DateOnly? HireDate { get; private set; }
    public virtual DateOnly? LeaveDate { get; private set; }

    protected EmploymentSpan() { }

    public EmploymentSpan(DateOnly? hireDate, DateOnly? leaveDate)
    {
        HireDate = hireDate;
        LeaveDate = leaveDate;
    }

    public virtual bool Covers(DateOnly date) => (HireDate == null || HireDate <= date) && (LeaveDate == null || date <= LeaveDate);

    /// <summary>两组任职区间覆盖情况不同的最早一天，完全相同返回 null。覆盖只在入职日与离职次日变化，逐个比这些日子即可。</summary>
    public static DateOnly? FirstDifference(IReadOnlyList<EmploymentSpan> before, IReadOnlyList<EmploymentSpan> after)
    {
        var candidates = before.Concat(after)
            .SelectMany(s => new[] { s.HireDate, s.LeaveDate is { } l && l < DateOnly.MaxValue ? l.AddDays(1) : (DateOnly?)null })
            .Where(d => d.HasValue).Select(d => d!.Value)
            .Append(DateOnly.MinValue).Distinct().OrderBy(d => d);
        foreach (var d in candidates)
            if (before.Any(s => s.Covers(d)) != after.Any(s => s.Covers(d))) return d;
        return null;
    }

    protected override IEnumerable<object> GetAtomicValues() { yield return HireDate!; yield return LeaveDate!; }

    // ABP 的 ValueObject 只提供 ValueEquals，不覆写 Equals/GetHashCode，需自行接入才能让 SequenceEqual 等按值比较
    public override bool Equals(object? obj) => obj != null && ValueEquals(obj);
    public override int GetHashCode() => HashCode.Combine(HireDate, LeaveDate);
}

using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

/// <summary>核算截止外的请假、外出、出差逐日剔除：跨周期的单子只丢截止已过的那几天。</summary>
public static class ExpiredRequestFilter
{
    /// <summary>比的是员工提交时间，与补卡同一口径；没有提交时间的单子（HR 纠正新建）不受截止约束。</summary>
    public static (List<T> Kept, int Expired) Split<T>(IEnumerable<T> requests, DateOnly date, Func<DateOnly, DateTime?>? cutoffUtcFor)
        where T : ImportedRequestBase
    {
        var all = requests.ToList();
        if (cutoffUtcFor?.Invoke(date) is not { } cutoff) return (all, 0);
        var kept = all.Where(r => r.SubmittedAtUtc == null || r.SubmittedAtUtc < cutoff).ToList();
        return (kept, all.Count - kept.Count);
    }
}

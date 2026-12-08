using System;

namespace JcStack.Attendance.Calculation;

/// <summary>一名员工在查询区间内的异常日汇总。一天可能同时命中多种类型，各类型计数之和因此可能大于 <see cref="IssueDays"/>。
/// <paramref name="ConfirmedDays"/> 是只有确认、没有其他纠正的天数，已包含在 <paramref name="ReviewedDays"/> 里。
/// 天数只说明有几天命中，旷工 1 小时也记 1 天；时长另由 <paramref name="AbsentMinutes"/> 等分钟合计给出。</summary>
public sealed record EmployeeIssueSummary(
    Guid EmployeeId,
    int IssueDays,
    int ReviewedDays,
    int ConfirmedDays,
    int AbsentDays,
    int LateDays,
    int EarlyLeaveDays,
    int MissingCheckInDays,
    int MissingCheckOutDays,
    int ShiftMismatchDays,
    int AbsentMinutes,
    int LateMinutes,
    int EarlyLeaveMinutes)
{
    public int UnreviewedDays => IssueDays - ReviewedDays;
}

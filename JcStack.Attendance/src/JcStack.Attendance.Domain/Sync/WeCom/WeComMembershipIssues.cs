using System;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Sync;

/// <summary>企微通讯录与花名册对不上的两类巡检判定。</summary>
public static class WeComMembershipIssues
{
    /// <summary>账号曾在通讯录、已不见，且员工当前任职在发现日之后仍在职（无离职日期或离职日期晚于发现日）。</summary>
    public static bool IsDeletedWhileEmployed(Employee employee, WeComMemberPresence? presence, TimeZoneInfo tz)
    {
        if (presence?.MissingSinceUtc is not { } missingSince) return false;

        var detectedOn = LocalTime.ToLocalDate(missingSince, tz);
        var leaveDate = employee.Employments[^1].LeaveDate;
        return leaveDate == null || leaveDate > detectedOn;
    }

    /// <summary>
    /// 企微同步开始以后（<paramref name="syncStartDate"/> 为 null 表示还没开始）这个绑定账号仍从未出现在通讯录，
    /// 且员工当前任职到同步开始那天还在职：更早离职的人，账号早在同步开始前就被企微删了，没出现过是正常的。
    /// </summary>
    public static bool IsNeverSeen(Employee employee, WeComMemberPresence? presence, DateOnly? syncStartDate)
    {
        if (presence != null || syncStartDate is not { } start) return false;

        var leaveDate = employee.Employments[^1].LeaveDate;
        return leaveDate == null || leaveDate >= start;
    }
}

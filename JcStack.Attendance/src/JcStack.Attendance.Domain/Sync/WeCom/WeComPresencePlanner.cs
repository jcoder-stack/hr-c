using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Sync;

/// <summary>本次通讯录里新出现的账号，与第一次被发现不见的账号。</summary>
public sealed record PresencePlan(IReadOnlyList<string> NewAccounts, IReadOnlyList<string> NewlyMissing);

public static class WeComPresencePlanner
{
    /// <summary>一次就有这么多账号不见、且超过在册人数一半，才当作通讯录异常；少量离职属于正常变化。技术性的安全阈值，不是业务参数。</summary>
    private const int MassVanishMinimum = 10;

    /// <summary>
    /// 通讯录人数是否异常减少；异常时调用方不更新在册情况：应用可见范围被改窄时接口只返回一部分人，照单全收会把半个公司记成已删除，
    /// 而「不见」的提醒只报一次，误报之后再也纠正不回来。
    /// </summary>
    public static bool IsPlausible(IReadOnlyCollection<WeComMemberPresence> known, PresencePlan plan, int memberCount)
    {
        var vanished = plan.NewlyMissing.Count;
        return memberCount > 0 && !(vanished >= MassVanishMinimum && vanished * 2 > PresentCount(known));
    }

    /// <summary>上次同步时仍在通讯录里的账号数。</summary>
    public static int PresentCount(IReadOnlyCollection<WeComMemberPresence> known) => known.Count(k => k.MissingSinceUtc == null);

    /// <summary>账号按字面比较（区分大小写，企微 userid 原样）；已记过「不见」的账号不重复报。</summary>
    public static PresencePlan Plan(IReadOnlyCollection<WeComMemberPresence> known, IReadOnlyCollection<string> currentMembers)
    {
        var current = new HashSet<string>(currentMembers, StringComparer.Ordinal);
        var knownAccounts = new HashSet<string>(known.Select(k => k.Account), StringComparer.Ordinal);

        var newAccounts = current.Where(a => !knownAccounts.Contains(a)).ToList();
        var newlyMissing = known
            .Where(k => k.MissingSinceUtc == null && !current.Contains(k.Account))
            .Select(k => k.Account)
            .ToList();
        return new PresencePlan(newAccounts, newlyMissing);
    }

    /// <summary>离职当天数据可能不全的日期：上次成功同步的本地日期 ～ 发现日（本地），只取员工在职的日子。</summary>
    public static IReadOnlyList<DateOnly> PossiblyIncompleteDays(Employee employee, DateTime? lastSyncedUtc, DateTime detectedUtc, TimeZoneInfo tz)
    {
        if (lastSyncedUtc is not { } last) return Array.Empty<DateOnly>();

        var from = LocalTime.ToLocalDate(last, tz);
        var to = LocalTime.ToLocalDate(detectedUtc, tz);
        var days = new List<DateOnly>();
        for (var d = from; d <= to; d = d.AddDays(1))
            if (employee.IsActiveOn(d)) days.Add(d);
        return days;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Punch;

/// <summary>参与「没排上班却打卡」判定的一张卡：时刻（UTC）、本地日期，以及按实际打卡配对后它所在卡对的归属日（没配上对为空）。</summary>
public sealed record OffSchedulePunch(DateTime AtUtc, DateOnly LocalDate, DateOnly? Owner);

/// <summary>没排上班却打卡的判定：一张卡落在本人任一工作日排班的归属窗口内就算排了班；排的是工作日的那天整天不列（人排了班，卡只是落在窗口外）。
/// 其余的卡按卡对归天：归属日早于本地日期的卡（前一晚夜班的尾卡与并入的后半段）不算本地那天的，算归属那天的——
/// 休息日晚上来上夜班，零点后的卡不落在任何工作日窗口里，列在休息日这一天；这一夜零点后漏打下班、没配上对的卡，
/// 早于次日工作日窗口开始的也列在休息日，否则它不归任何一天，HR 无从处理。</summary>
public static class OffSchedulePunches
{
    /// <param name="date">要列的那一天（本地）。</param>
    /// <param name="workday">这天的排班行是工作日。</param>
    /// <param name="punches">本人这天及次日的有效卡（作废的不在其中）。</param>
    /// <param name="workdayWindows">本人各工作日排班的归属窗口（UTC，左闭右开）。</param>
    /// <param name="nextWorkdayStartUtc">次日排的是工作日时它的窗口开始；次日不是工作日或没有排班行为空（那天的卡由那天自己列）。</param>
    /// <returns>这天要核对的卡，按时刻排好。</returns>
    public static IReadOnlyList<DateTime> Assign(DateOnly date, bool workday, IReadOnlyList<OffSchedulePunch> punches,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> workdayWindows, DateTime? nextWorkdayStartUtc)
    {
        if (workday) return Array.Empty<DateTime>();
        // 这一夜零点后最早的一张配上对的卡；没有就是休息日没上夜班，次日凌晨的游离卡与这天无关
        var nightTail = punches.Where(p => p.Owner == date && p.LocalDate > date).Select(p => (DateTime?)p.AtUtc).Min();
        return punches
            .Where(p => p.LocalDate == date
                ? !(p.Owner < date)
                : (p.LocalDate > date && p.Owner == date)
                  || (p.Owner == null && p.LocalDate == date.AddDays(1) && nightTail < p.AtUtc && p.AtUtc < nextWorkdayStartUtc))
            .Where(p => !workdayWindows.Any(w => w.StartUtc <= p.AtUtc && p.AtUtc < w.EndUtc))
            .Select(p => p.AtUtc)
            .Order()
            .ToList();
    }
}

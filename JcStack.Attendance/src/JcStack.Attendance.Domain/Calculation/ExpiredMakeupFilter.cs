using System;
using System.Collections.Generic;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

/// <summary>核算截止外的补卡剔除逻辑，与 AttendanceCalculator 分开保持纯函数可单测。</summary>
public static class ExpiredMakeupFilter
{
    /// <summary>按分钟而非 Source 匹配：补卡进系统有两条路——MakeupImporter 生成 Source=Makeup 的打卡，
    /// 或企微导出里已合并成「正常(补卡)」的 Source=WeCom 打卡；两条路的打卡分钟都等于申请里的补卡时刻。</summary>
    public static IReadOnlySet<Guid> Resolve(IReadOnlyList<MakeupRequest> makeups, IReadOnlyList<PunchRecord> punches, Func<DateOnly, DateTime?> cutoffUtcFor)
    {
        var excluded = new HashSet<Guid>();
        foreach (var makeup in makeups)
        {
            // 比的是员工提交时间：按时提交、审批拖过截止，不该让员工背缺卡
            var cutoff = cutoffUtcFor(makeup.Date);
            if (cutoff == null || makeup.SubmittedAtUtc == null || makeup.SubmittedAtUtc < cutoff) continue;

            var minute = TruncateToMinute(makeup.PunchTimeUtc);
            foreach (var punch in punches)
                if (TruncateToMinute(punch.PunchTimeUtc) == minute) excluded.Add(punch.Id);
        }
        return excluded;
    }

    private static DateTime TruncateToMinute(DateTime value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMinute));
}

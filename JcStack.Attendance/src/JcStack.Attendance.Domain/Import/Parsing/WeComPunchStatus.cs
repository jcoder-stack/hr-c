using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Import.Parsing;

/// <summary>企微打卡明细的「打卡类型」「打卡状态」是企微系统生成的固定写法，按前缀取上下班与失效 / 校准标记。</summary>
public static class WeComPunchStatus
{
    public static PunchType? SideOf(string punchTypeText) => punchTypeText switch
    {
        "上班" => PunchType.CheckIn,
        "下班" => PunchType.CheckOut,
        _ => null
    };

    /// <summary>补卡班次是企微按当天班次带出来的原文，只作复核参考：前缀对得上就照抄上下班，对不上留空，不推断。</summary>
    public static PunchType? MakeupSideOf(string? slot)
    {
        if (slot == null) return null;
        if (slot.StartsWith("上班")) return PunchType.CheckIn;
        if (slot.StartsWith("下班")) return PunchType.CheckOut;
        return null;
    }

    public static WeComPunchMark MarkOf(string? status)
    {
        var s = (status ?? "").Trim();
        if (s.StartsWith("失效")) return WeComPunchMark.Invalid;
        if (s.Contains("管理员校准")) return WeComPunchMark.Calibrated;
        return WeComPunchMark.None;
    }
}

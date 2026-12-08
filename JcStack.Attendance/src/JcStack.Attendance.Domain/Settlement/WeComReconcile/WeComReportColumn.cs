using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Settlement.WeComReconcile;

/// <summary>企微月报里与系统比对的一列。</summary>
/// <param name="Key">企微表头去掉括号单位后的文字。</param>
/// <param name="Unit">企微这一格的单位：天 / 小时 / 分钟 / 次。</param>
/// <param name="PunchBased">打卡类列：全勤推定的人不看打卡，这类列没有可比性。</param>
/// <param name="DisplayDecimals">企微这一列显示格式固定的小数位；是显示精度，不是业务容差。</param>
public sealed record WeComReportColumn(string Key, string Unit, bool PunchBased, int DisplayDecimals, LeaveType? LeaveType = null)
{
    public bool DayBased => Unit == "天" && (LeaveType != null || Key == WeComReportColumns.BusinessTrip);
}

public static class WeComReportColumns
{
    public const string ScheduledDays = "应出勤天数";
    public const string ActualDays = "实际出勤天数";
    public const string WorkHours = "实际工作时长";
    public const string LateCount = "迟到次数";
    public const string LateMinutes = "迟到时长";
    public const string EarlyCount = "早退次数";
    public const string EarlyMinutes = "早退时长";
    public const string AbsentMinutes = "旷工时长";
    public const string MissingCount = "缺卡次数";
    public const string MakeupCount = "补卡次数";
    public const string Outing = "外出";
    public const string BusinessTrip = "出差";

    public static readonly IReadOnlyList<WeComReportColumn> All = new[]
    {
        new WeComReportColumn(ScheduledDays, "天", false, 0),
        new WeComReportColumn(ActualDays, "天", true, 1),
        new WeComReportColumn(WorkHours, "小时", true, 1),
        new WeComReportColumn(LateCount, "次", true, 0),
        new WeComReportColumn(LateMinutes, "分钟", true, 0),
        new WeComReportColumn(EarlyCount, "次", true, 0),
        new WeComReportColumn(EarlyMinutes, "分钟", true, 0),
        new WeComReportColumn(AbsentMinutes, "分钟", true, 0),
        new WeComReportColumn(MissingCount, "次", true, 0),
        new WeComReportColumn(MakeupCount, "次", true, 0),
        new WeComReportColumn(Outing, "小时", false, 1),
        new WeComReportColumn(BusinessTrip, "天", false, 1),
        new WeComReportColumn("年假", "小时", false, 1, Request.LeaveType.Annual),
        new WeComReportColumn("事假", "小时", false, 1, Request.LeaveType.Personal),
        new WeComReportColumn("调休假", "小时", false, 1, Request.LeaveType.CompensatoryTime),
        new WeComReportColumn("工伤假", "小时", false, 1, Request.LeaveType.WorkInjury),
        new WeComReportColumn("病假", "天", false, 1, Request.LeaveType.Sick),
        new WeComReportColumn("婚假", "天", false, 1, Request.LeaveType.Marriage),
        new WeComReportColumn("产假", "天", false, 1, Request.LeaveType.Maternity),
        new WeComReportColumn("陪产假", "天", false, 1, Request.LeaveType.Paternity),
        new WeComReportColumn("丧假", "天", false, 1, Request.LeaveType.Bereavement)
    };

    private static readonly Dictionary<string, WeComReportColumn> ByKey = All.ToDictionary(c => c.Key);

    /// <summary>口径依赖企微自己的判定、或系统没有这个概念的列：认得，但不比。</summary>
    private static readonly HashSet<string> NotCompared = new()
    {
        "休息天数", "正常天数", "异常天数", "标准工作时长", "异常合计", "旷工次数", "地点异常", "设备异常", "审批打卡次数", "外勤次数"
    };

    public const string AccountHeader = "账号";
    public const string NameHeader = "姓名";
    public const string DepartmentHeader = "部门";

    /// <summary>身份类列：不比，也不算认不出。</summary>
    private static readonly HashSet<string> Identity = new() { AccountHeader, "企微账号", NameHeader, DepartmentHeader, "所在部门", "所属规则", "职务", "工号" };

    private static readonly Regex UnitSuffix = new(@"\s*[(（][^()（）]*[)）]\s*$", RegexOptions.Compiled);
    private static readonly Regex DayColumn = new(@"^(\d{1,2})(?:[号日]|\s.*)?$", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>企微表头带单位后缀，如「迟到次数(次)」；匹配前去掉。</summary>
    public static string BaseKey(string header) => UnitSuffix.Replace(header.Trim(), "").Trim();

    public static WeComReportColumn? Find(string baseKey) => ByKey.GetValueOrDefault(baseKey);

    public static bool IsIdentity(string baseKey) => Identity.Contains(baseKey);

    public static bool IsAccount(string baseKey) => baseKey is AccountHeader or "企微账号";

    /// <summary>加班各列与每天一列的逐日状态（「1\n星期二」）认得，但不比。</summary>
    public static bool IsNotCompared(string baseKey)
    {
        if (NotCompared.Contains(baseKey) || baseKey.Contains("加班")) return true;
        var day = DayColumn.Match(baseKey);
        return day.Success && int.Parse(day.Groups[1].Value) is >= 1 and <= 31;
    }

    public static bool IsRecognised(string baseKey) => Find(baseKey) != null || IsNotCompared(baseKey) || IsIdentity(baseKey);
}

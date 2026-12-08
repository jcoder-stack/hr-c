using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using JcStack.Attendance.Punch;

namespace JcStack.Attendance.Import.Parsing;

public sealed record PunchRow(int RowNo, string Account, string Name, string? DepartmentPath, string? RuleName, string PunchTypeText,
    DateOnly Date, TimeSpan? Time, bool NextDay, string? Status, string? RequestText = null, bool FromApi = false)
{
    [JsonIgnore] public bool HasPunch => Time.HasValue;
    [JsonIgnore] public bool IsOuting => PunchTypeText == "外出打卡";
    /// <summary>本地打卡时刻(次日已加一天)。仅在 HasPunch 时有意义。</summary>
    [JsonIgnore] public DateTime LocalPunchTime => Date.AddDays(NextDay ? 1 : 0).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified).Add(Time!.Value);
}

/// <param name="RuleId">企微规则 id；只有接口同步带，文件导入为空。</param>
public sealed record PunchSnapshotRow(string Account, DateOnly Date, string? RuleName, string? ShiftText, long? RuleId = null);

/// <summary>文件里的一行原文，账号或日期认不出来的行不留：查看时靠这两个定位。</summary>
public sealed record WeComRawRow(WeComRawSheet Sheet, int RowNo, string Account, DateOnly Date, IReadOnlyList<WeComRawCell> Cells);

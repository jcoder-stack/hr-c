using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Sync;

/// <summary>由接口返回的审批单内容拼出与企微 Excel 导出一致的显示字段。</summary>
public static class ApprovalTextBuilder
{
    private const int StatusApproved = 2;
    private const int StatusRevokedAfterApproval = 6;

    /// <summary>按配置顺序取第一个有值的控件；没配或都没值返回 null。</summary>
    public static string? FieldValue(IReadOnlyList<WeComApprovalControl> controls, IReadOnlyList<string> ids)
    {
        foreach (var id in ids)
        {
            var text = controls.FirstOrDefault(c => c.Id == id)?.Text;
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }
        return null;
    }

    /// <summary>审批流水一行一个动作；单据已通过或通过后撤销时，再按抄送名单追加抄送行。</summary>
    public static string? ApprovalComment(WeComApproval a, Func<string, string> nameOf, TimeZoneInfo tz)
    {
        if (a.Extras is not { } extras || extras.Actions.Count == 0) return null;

        var lines = new List<string>();
        var approvedAt = new Dictionary<string, List<DateTime>>();
        foreach (var act in extras.Actions)
        {
            var action = ActionText(act.Status);
            var hasSpeech = !string.IsNullOrEmpty(act.Speech);
            var action2 = action;
            if (act.Status == StatusApproved)
            {
                var earlier = approvedAt.GetValueOrDefault(act.UserId);
                if (!hasSpeech && earlier != null && earlier.Contains(act.TimeUtc)) action2 = "已自动同意";
                if (earlier == null) approvedAt[act.UserId] = earlier = [];
                earlier.Add(act.TimeUtc);
            }
            lines.Add($"{action}|{nameOf(act.UserId)}{act.Speech} {action2}  {TimeText(act.TimeUtc, tz)}");
        }

        if (a.Status is StatusApproved or StatusRevokedAfterApproval)
        {
            var last = TimeText(extras.Actions.Max(x => x.TimeUtc), tz);
            lines.AddRange(extras.Notifyees.Select(u => $"已抄送|{nameOf(u)} 已抄送  {last}"));
        }
        return string.Join("\n", lines);
    }

    /// <summary>单据评论一条一行，附件数与内容按 Excel 的写法接在冒号后。</summary>
    public static string? Remark(WeComApproval a, Func<string, string> nameOf, TimeZoneInfo tz)
    {
        if (a.Extras is not { Comments.Count: > 0 } extras) return null;
        return string.Join("\n", extras.Comments.Select(c =>
        {
            var time = LocalTime.ToLocal(c.TimeUtc, tz).ToString("yyyy/M/d HH:mm:ss", CultureInfo.InvariantCulture);
            var attachment = c.AttachmentCount > 0 ? $"[{c.AttachmentCount}个附件]" : "";
            var content = string.IsNullOrEmpty(c.Content) ? "" : " " + c.Content;
            return $"{nameOf(c.UserId)}({time}):{attachment}{content}";
        }));
    }

    private static string ActionText(int status) => status switch
    {
        2 => "已同意",
        3 => "已驳回",
        4 => "已转审",
        11 => "已退回",
        _ => "已处理"
    };

    private static string TimeText(DateTime utc, TimeZoneInfo tz)
        => LocalTime.ToLocal(utc, tz).ToString("M/d HH:mm", CultureInfo.InvariantCulture);
}

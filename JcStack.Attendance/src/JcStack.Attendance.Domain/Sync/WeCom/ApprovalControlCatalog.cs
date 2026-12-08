using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Sync;

/// <summary>一类审批单里出现过的一个控件；<paramref name="Count"/> 为出现它的单据张数。</summary>
public sealed record ApprovalControlSummary(string Id, string? Title, string Type, int Count);

/// <summary>把几张审批单的文本 / 单选控件合并成清单，供设置页挑选映射；只给控件，不给控件值。</summary>
public static class ApprovalControlCatalog
{
    private static readonly HashSet<string> MappableTypes = new(StringComparer.Ordinal) { "Text", "Textarea", "Selector" };

    /// <summary>按 ID 去重，标题与类型取最新那张；按出现张数降序、再按标题排序。</summary>
    /// <param name="newestFirst">按提交从新到旧排好的审批单。</param>
    public static IReadOnlyList<ApprovalControlSummary> Merge(IEnumerable<WeComApproval> newestFirst)
    {
        var latest = new Dictionary<string, WeComApprovalControl>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var approval in newestFirst)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var control in approval.Extras?.Controls ?? [])
            {
                if (!MappableTypes.Contains(control.Type) || !ids.Add(control.Id)) continue;
                latest.TryAdd(control.Id, control);
                counts[control.Id] = counts.GetValueOrDefault(control.Id) + 1;
            }
        }

        return latest.Values
            .Select(c => new ApprovalControlSummary(c.Id, c.Title, c.Type, counts[c.Id]))
            .OrderByDescending(c => c.Count)
            .ThenBy(c => c.Title ?? "", StringComparer.Ordinal)
            .ThenBy(c => c.Id, StringComparer.Ordinal)
            .ToList();
    }
}

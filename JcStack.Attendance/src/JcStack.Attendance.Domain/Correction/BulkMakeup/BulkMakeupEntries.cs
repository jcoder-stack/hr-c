using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Correction.BulkMakeup;

/// <summary>不经 Excel、按条目提交的一天补卡（对话里批量补卡用）；<see cref="Time"/> 的写法与补卡表的格子相同。</summary>
public sealed record BulkMakeupEntry(string Account, DateOnly Date, IReadOnlyList<BulkMakeupEntryCard> Cards, bool? CountAsMakeup, string Remark);

/// <param name="Segment">第几段；为空时取这一天这一侧唯一缺的那张卡。</param>
public sealed record BulkMakeupEntryCard(int? Segment, PunchType Side, string Time);

/// <summary>把条目转成补卡表的行，之后与上传的文件走同一套 <see cref="BulkMakeupImport.Validate"/>；行号是条目序号（从 1 起）。</summary>
public static class BulkMakeupEntries
{
    public static (List<BulkMakeupRow> Rows, List<BulkMakeupError> Errors) ToRows(IReadOnlyList<BulkMakeupEntry> entries,
        IReadOnlyDictionary<string, Guid> accounts, IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), MissingCardDay> listed)
    {
        var rows = new List<BulkMakeupRow>();
        var errors = new List<BulkMakeupError>();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var row = i + 1;
            var day = accounts.TryGetValue(entry.Account, out var employeeId) ? listed.GetValueOrDefault((employeeId, entry.Date)) : null;
            var cells = new List<BulkMakeupCell>();
            var ok = true;
            foreach (var card in entry.Cards)
            {
                var segment = card.Segment ?? ResolveSegment(day, card.Side);
                if (segment == null)
                {
                    errors.Add(new BulkMakeupError(row, entry.Account, entry.Date, BulkMakeupSheet.SideName(card.Side), BulkMakeupErrorKind.AmbiguousSegment,
                        $"这天班次有多段，{BulkMakeupSheet.SideName(card.Side)}卡「{card.Time}」要写明第几段"));
                    ok = false;
                    continue;
                }
                if (cells.Any(c => c.Segment == segment && c.Side == card.Side))
                {
                    errors.Add(new BulkMakeupError(row, entry.Account, entry.Date, BulkMakeupSheet.CardColumn(segment.Value, card.Side), BulkMakeupErrorKind.DuplicateCard,
                        $"{BulkMakeupSheet.CardColumn(segment.Value, card.Side)}写了两次"));
                    ok = false;
                    continue;
                }
                cells.Add(new BulkMakeupCell(segment.Value, card.Side, card.Time));
            }
            if (!ok) continue;
            var count = entry.CountAsMakeup switch { true => BulkMakeupSheet.Yes, false => BulkMakeupSheet.No, null => null };
            rows.Add(new BulkMakeupRow(row, entry.Account, entry.Date.ToString(BulkMakeupSheet.DateFormat), cells, count, entry.Remark.Trim()));
        }
        return (rows, errors);
    }

    /// <summary>这一侧此刻只缺一张卡就是它；只有一段（或这天已不再列出，之后整行跳过）就是第 1 段；其余分不清。</summary>
    private static int? ResolveSegment(MissingCardDay? day, PunchType side)
    {
        if (day == null || day.SegmentCount <= 1) return 1;
        var missing = day.Cards.Where(c => c.Side == side && c.State == MakeupCardState.Missing).ToList();
        return missing.Count == 1 ? missing[0].Segment : null;
    }
}

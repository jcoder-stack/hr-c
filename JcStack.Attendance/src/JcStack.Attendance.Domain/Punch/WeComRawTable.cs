using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Punch;

public sealed record WeComRawColumn(string? Group, string Name);

public sealed record WeComRawTableRow(DateOnly Date, IReadOnlyList<WeComRawCell?> Cells);

/// <summary>把原文行铺成一张表。企微的假勤类型列随导出变化，一个周期可能跨两份文件，列取并集，按首次出现的顺序。</summary>
public sealed record WeComRawTable(IReadOnlyList<WeComRawColumn> Columns, IReadOnlyList<WeComRawTableRow> Rows)
{
    public static WeComRawTable From(IEnumerable<WeComRawPunchRow> rows)
    {
        var ordered = rows.OrderBy(r => r.Date).ThenBy(r => r.RowNo).ToList();
        var columns = ordered.SelectMany(r => r.Cells).Select(c => new WeComRawColumn(c.Group, c.Name)).Distinct().ToList();
        return new WeComRawTable(columns, ordered.Select(r =>
        {
            var cells = r.Cells.ToLookup(c => new WeComRawColumn(c.Group, c.Name));
            return new WeComRawTableRow(r.Date, columns.Select(c => cells[c].FirstOrDefault()).ToList());
        }).ToList());
    }
}

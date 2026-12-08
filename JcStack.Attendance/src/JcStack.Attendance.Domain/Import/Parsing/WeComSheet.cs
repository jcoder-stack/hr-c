using System.Collections.Generic;

namespace JcStack.Attendance.Import.Parsing;

/// <param name="RawValues">与 <see cref="WeComSheet.RawColumns"/> 一一对应的单元格原文。</param>
/// <param name="RawStyles">同样一一对应；只有带样式读取时才有。</param>
public sealed record WeComSheetRow(int RowNo, IReadOnlyDictionary<string, string?> Cells, IReadOnlyList<string?>? RawValues = null, IReadOnlyList<WeComCellStyle?>? RawStyles = null)
{
    public string? Get(string column) => Cells.TryGetValue(column, out var v) ? v : null;
}

/// <summary>文件里的一列。Group 是两行表头的上一行；上班1、下班1 下面都叫「打卡时间」，只有带上它才分得开。</summary>
public sealed record WeComSheetColumn(string? Group, string Name);

/// <summary>Preamble = 表头之前各行的首个非空文本（含「制表时间…(UTC+8)」）。Columns 里重名只留第一个，供按列名取值；
/// RawColumns 是文件的全部列，一列不少。</summary>
public sealed record WeComSheet(string Name, IReadOnlyList<string> Preamble, IReadOnlyList<string> Columns, IReadOnlyList<WeComSheetRow> Rows, IReadOnlyList<WeComSheetColumn>? RawColumns = null);

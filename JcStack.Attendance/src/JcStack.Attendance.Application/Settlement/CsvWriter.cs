using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace JcStack.Attendance.Settlement;

/// <summary>给 Excel 直接打开的 CSV：UTF-8 BOM、CRLF；以 = + - @ 制表符 回车 开头的单元格前加撇号，防止公式注入。</summary>
public static class CsvWriter
{
    private static readonly char[] FormulaStarters = { '=', '+', '-', '@', '\t', '\r' };

    public static byte[] Write(IEnumerable<string> headers, IEnumerable<IEnumerable<object?>> rows)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(",", headers.Select(Cell))).Append("\r\n");
        foreach (var row in rows) sb.Append(string.Join(",", row.Select(Cell))).Append("\r\n");
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        return Encoding.UTF8.GetPreamble().Concat(body).ToArray();
    }

    public static string Cell(object? value)
    {
        var text = value switch
        {
            null => "",
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime t => t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            decimal m => m.ToString(CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };
        if (text.Length == 0) return "";
        if (value is string && FormulaStarters.Contains(text[0])) text = "'" + text;
        return text.IndexOfAny(new[] { ',', '"', '\n', '\r', '\'' }) >= 0 || text.StartsWith('\'') ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MiniExcelLibs;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Parsing;

public class MiniExcelWeComFileReader : IWeComFileReader, ITransientDependency
{
    public virtual IReadOnlyList<string> GetSheetNames(Stream stream)
    {
        stream.Position = 0;
        return MiniExcel.GetSheetNames(stream);
    }

    public virtual WorkbookSignature ReadSignature(Stream stream, int maxScanRows = 10)
    {
        var names = GetSheetNames(stream);
        if (names.Count > AttendanceConsts.MaxImportSheets)
            throw new BusinessException(AttendanceErrorCodes.ImportTooManySheets)
                .WithData("Count", names.Count).WithData("Max", AttendanceConsts.MaxImportSheets);
        var texts = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var name in names)
        {
            var collected = new List<string>();
            foreach (var row in QueryRows(stream, name).Take(maxScanRows))
                collected.AddRange(row.Values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()));
            texts[name] = collected.Distinct().ToList();
        }
        return new WorkbookSignature(names, texts);
    }

    public virtual WeComSheet ReadSheet(Stream stream, string sheetName, IReadOnlyCollection<string> requiredColumns, bool twoRowHeader = false)
        => Read(stream, sheetName, requiredColumns, twoRowHeader, null);

    public virtual WeComSheet ReadStyledSheet(Stream stream, string sheetName, IReadOnlyCollection<string> requiredColumns, bool twoRowHeader = false)
        => Read(stream, sheetName, requiredColumns, twoRowHeader, WeComCellStyleReader.Read(stream, sheetName));

    private WeComSheet Read(Stream stream, string sheetName, IReadOnlyCollection<string> requiredColumns, bool twoRowHeader, Dictionary<(int Row, string Column), WeComCellStyle>? styles)
    {
        if (!GetSheetNames(stream).Contains(sheetName))
            throw new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid).WithData("Reason", $"缺少工作表「{sheetName}」");

        var raw = QueryRows(stream, sheetName).Take(AttendanceConsts.MaxImportRows + 1).ToList();
        if (raw.Count > AttendanceConsts.MaxImportRows)
            throw new BusinessException(AttendanceErrorCodes.ImportTooManyRows).WithData("Max", AttendanceConsts.MaxImportRows);
        // 先找单行表头；twoRowHeader 时再找「上一行补空格」的两行表头：合并版花名册把 序号 / 档案编号 / 姓名 放在第 1 行、其余列名放在第 2 行
        var headerIndex = raw.FindIndex(r => HasAll(HeaderNames(r, null), requiredColumns));
        if (headerIndex < 0 && twoRowHeader)
            headerIndex = Enumerable.Range(1, Math.Max(0, raw.Count - 1)).FirstOrDefault(i => HasAll(HeaderNames(raw[i], raw[i - 1]), requiredColumns), -1);
        if (headerIndex < 0)
            throw new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid).WithData("Reason", $"「{sheetName}」缺少列：{string.Join("、", requiredColumns)}");

        var above = twoRowHeader && headerIndex > 0 ? raw[headerIndex - 1] : null;
        var columns = HeaderNames(raw[headerIndex], above);
        var rawColumns = RawColumns(raw[headerIndex], above);

        var preamble = raw.Take(headerIndex).Select(r => r.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "").ToList();
        var rows = new List<WeComSheetRow>();
        // MiniExcel 不跳过空行，下标加一就是 Excel 行号，样式靠它对上单元格
        foreach (var (r, index) in raw.Select((row, index) => (row, index)).Skip(headerIndex + 1))
        {
            var cells = columns.ToDictionary(kv => kv.Value, kv => NullIfEmpty(r.GetValueOrDefault(kv.Key)));
            if (cells.Values.All(v => v == null)) continue;
            rows.Add(new WeComSheetRow(rows.Count + 1, cells, rawColumns.Select(c => NullIfEmpty(r.GetValueOrDefault(c.Key))).ToList(),
                styles == null ? null : rawColumns.Select(c => styles.GetValueOrDefault((index + 1, c.Key))).ToList()));
        }
        return new WeComSheet(sheetName, preamble, columns.Values.ToList(), rows, rawColumns.Select(c => c.Column).ToList());
    }

    /// <summary>列字母 → 列名：取表头行的值，表头行为空时取上一行（分组表头）的值；重名只保留第一个。</summary>
    private static Dictionary<string, string> HeaderNames(Dictionary<string, string?> header, Dictionary<string, string?>? above)
    {
        var columns = new Dictionary<string, string>();
        foreach (var key in header.Keys.Union(above?.Keys ?? Enumerable.Empty<string>()).OrderBy(ColumnOrder))
        {
            var name = header.GetValueOrDefault(key)?.Trim();
            if (string.IsNullOrEmpty(name)) name = above?.GetValueOrDefault(key)?.Trim();
            if (!string.IsNullOrEmpty(name) && !columns.ContainsValue(name)) columns[key] = name;
        }
        return columns;
    }

    /// <summary>上一行是合并单元格，只有分组的第一列有值，往后沿用；只在上一行有名字的列（时间、姓名…）不属于任何分组。</summary>
    private static List<(string Key, WeComSheetColumn Column)> RawColumns(Dictionary<string, string?> header, Dictionary<string, string?>? above)
    {
        var columns = new List<(string, WeComSheetColumn)>();
        string? group = null;
        foreach (var key in header.Keys.Union(above?.Keys ?? Enumerable.Empty<string>()).OrderBy(ColumnOrder))
        {
            var name = NullIfEmpty(header.GetValueOrDefault(key));
            var upper = NullIfEmpty(above?.GetValueOrDefault(key));
            if (upper != null) group = upper;
            if (name != null) columns.Add((key, new WeComSheetColumn(group, name)));
            else if (upper != null) columns.Add((key, new WeComSheetColumn(null, upper)));
        }
        return columns;
    }

    private static bool HasAll(Dictionary<string, string> columns, IReadOnlyCollection<string> required)
        => required.All(columns.ContainsValue);

    private static IEnumerable<Dictionary<string, string?>> QueryRows(Stream stream, string sheetName)
    {
        stream.Position = 0;
        return MiniExcel.Query(stream, useHeaderRow: false, sheetName: sheetName, excelType: ExcelType.XLSX)
            .Select(r => ((IDictionary<string, object>)r).ToDictionary(kv => kv.Key, kv => CellToString(kv.Value)));
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static int ColumnOrder(string letters) => letters.Aggregate(0, (acc, c) => acc * 26 + (c - 'A' + 1));

    /// <summary>企微导出全是文本单元格；数字/日期单元格只在人工改过的文件里出现，按原样还原为文本。</summary>
    private static string? CellToString(object? value) => value switch
    {
        null => null,
        string s => s,
        DateTime dt => dt.ToString("yyyy/M/d HH:mm:ss", CultureInfo.InvariantCulture),
        double d when Math.Abs(d - Math.Round(d)) < 1e-9 && Math.Abs(d) < 1e15 => ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };
}

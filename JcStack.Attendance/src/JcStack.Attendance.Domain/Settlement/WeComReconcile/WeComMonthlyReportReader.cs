using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MiniExcelLibs;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Settlement.WeComReconcile;

/// <summary>把企微导出的月报 xlsx 读成 <see cref="WeComMonthlyReport"/>；只在内存里读，不落盘。</summary>
public class WeComMonthlyReportReader : ITransientDependency
{
    public virtual WeComMonthlyReport Read(Stream stream)
    {
        List<IReadOnlyList<string?>> rows;
        try
        {
            stream.Position = 0;
            var sheet = MiniExcel.GetSheetNames(stream).FirstOrDefault()
                        ?? throw new BusinessException(AttendanceErrorCodes.WeComReportInvalid).WithData("Reason", "文件里没有工作表");
            stream.Position = 0;
            rows = MiniExcel.Query(stream, useHeaderRow: false, sheetName: sheet, excelType: ExcelType.XLSX)
                .Take(AttendanceConsts.MaxImportRows + 1)
                .Select(r => ToRow((IDictionary<string, object>)r))
                .ToList();
        }
        catch (Exception e) when (e is not BusinessException)
        {
            throw new BusinessException(AttendanceErrorCodes.WeComReportInvalid)
                .WithData("Reason", "这个文件不是有效的 xlsx，请从企微导出月报后直接上传，不要改扩展名");
        }
        if (rows.Count > AttendanceConsts.MaxImportRows)
            throw new BusinessException(AttendanceErrorCodes.ImportTooManyRows).WithData("Max", AttendanceConsts.MaxImportRows);
        return WeComMonthlyReportParser.Parse(rows);
    }

    private static IReadOnlyList<string?> ToRow(IDictionary<string, object> cells)
    {
        var row = new List<string?>();
        foreach (var (letters, value) in cells.OrderBy(kv => ColumnOrder(kv.Key)))
        {
            var index = ColumnOrder(letters) - 1;
            while (row.Count < index) row.Add(null);
            row.Add(CellToString(value));
        }
        return row;
    }

    private static int ColumnOrder(string letters) => letters.Aggregate(0, (acc, c) => acc * 26 + (c - 'A' + 1));

    /// <summary>企微月报的数字格子丢了显示格式（「0.0」格式的 20 读出来是 20）；显示精度由列的固定小数位补回，见 <see cref="WeComReportColumn.DisplayDecimals"/>。</summary>
    private static string? CellToString(object? value) => value switch
    {
        null => null,
        string s => s,
        double d => ((decimal)d).ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MiniExcelLibs;
using Volo.Abp;

namespace JcStack.Attendance.Correction;

/// <summary>把 HR 填回的 xlsx 读成格子网格：取指定工作表（没有就取第一张），格子保留原值类型，空格补 null；只在内存里读，不落盘。</summary>
public static class SheetGrid
{
    /// <param name="invalid">文件读不了时抛的异常，参数是原因。</param>
    public static List<IReadOnlyList<object?>> Read(Stream stream, string sheetName, Func<string, BusinessException> invalid)
    {
        List<IReadOnlyList<object?>> grid;
        try
        {
            stream.Position = 0;
            var names = MiniExcel.GetSheetNames(stream);
            var sheet = names.Contains(sheetName) ? sheetName : names.FirstOrDefault();
            if (sheet == null) throw invalid("没有工作表");
            stream.Position = 0;
            grid = MiniExcel.Query(stream, useHeaderRow: false, sheetName: sheet, excelType: ExcelType.XLSX)
                .Take(AttendanceConsts.MaxImportRows + 2)
                .Select(r => ToRow((IDictionary<string, object>)r))
                .ToList();
        }
        catch (Exception e) when (e is not BusinessException)
        {
            throw invalid("不是有效的 xlsx");
        }
        if (grid.Count > AttendanceConsts.MaxImportRows + 1)
            throw new BusinessException(AttendanceErrorCodes.ImportTooManyRows).WithData("Max", AttendanceConsts.MaxImportRows);
        return grid;
    }

    private static IReadOnlyList<object?> ToRow(IDictionary<string, object> cells)
    {
        var row = new List<object?>();
        foreach (var (letters, value) in cells.OrderBy(kv => ColumnOrder(kv.Key)))
        {
            var index = ColumnOrder(letters) - 1;
            while (row.Count < index) row.Add(null);
            row.Add(value);
        }
        return row;
    }

    private static int ColumnOrder(string letters) => letters.Aggregate(0, (acc, c) => acc * 26 + (c - 'A' + 1));
}

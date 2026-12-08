using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MiniExcelLibs;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Settlement.FrontlineReconcile;

/// <summary>把文员的考勤统计表 xlsx 逐张工作表读出来；只在内存里读，不落盘。</summary>
public class FrontlineWorkbookReader : ITransientDependency
{
    public virtual List<FrontlineSheet> Read(Stream stream)
    {
        try
        {
            stream.Position = 0;
            var names = MiniExcel.GetSheetNames(stream);
            if (names.Count > AttendanceConsts.MaxImportSheets)
                throw new BusinessException(AttendanceErrorCodes.ImportTooManySheets).WithData("Count", names.Count).WithData("Max", AttendanceConsts.MaxImportSheets);
            var sheets = new List<FrontlineSheet>();
            foreach (var name in names)
            {
                stream.Position = 0;
                var rows = MiniExcel.Query(stream, useHeaderRow: false, sheetName: name, excelType: ExcelType.XLSX)
                    .Take(AttendanceConsts.MaxImportRows + 1)
                    .Select(r => ToRow((IDictionary<string, object>)r))
                    .ToList();
                if (rows.Count > AttendanceConsts.MaxImportRows)
                    throw new BusinessException(AttendanceErrorCodes.ImportTooManyRows).WithData("Max", AttendanceConsts.MaxImportRows);
                sheets.Add(FrontlineSheetParser.Parse(name, rows));
            }
            return sheets;
        }
        catch (Exception e) when (e is not BusinessException)
        {
            throw new BusinessException(AttendanceErrorCodes.FrontlineSheetInvalid).WithData("Reason", "不是有效的 xlsx");
        }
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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ExcelDataReader;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>把加班机导出的 .xls / .xlsx 第一张工作表读成文本网格；只在内存里读，不落盘。</summary>
public class OvertimeMachineWorkbookReader : ITransientDependency
{
    public virtual IReadOnlyList<IReadOnlyList<string?>> Read(Stream stream)
    {
        try
        {
            // .xls 里的中文是 CP936，运行时默认不带这个编码
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            stream.Position = 0;
            using var reader = ExcelReaderFactory.CreateReader(stream);
            var rows = new List<IReadOnlyList<string?>>();
            while (reader.Read())
            {
                if (rows.Count >= AttendanceConsts.MaxImportRows)
                    throw new BusinessException(AttendanceErrorCodes.ImportTooManyRows).WithData("Max", AttendanceConsts.MaxImportRows);
                var cells = new string?[reader.FieldCount];
                for (var i = 0; i < cells.Length; i++) cells[i] = ToText(reader.GetValue(i));
                rows.Add(cells);
            }
            return rows;
        }
        catch (Exception e) when (e is not BusinessException)
        {
            throw new BusinessException(AttendanceErrorCodes.OvertimeMachineSheetInvalid).WithData("Reason", "不是有效的 xls / xlsx");
        }
    }

    private static string? ToText(object? value) => value switch
    {
        null => null,
        string s => s,
        double d => d.ToString("0.##########", CultureInfo.InvariantCulture),
        DateTime t => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };
}

using System.Collections.Generic;
using System.IO;

namespace JcStack.Attendance.Import.Parsing;

public interface IWeComFileReader
{
    IReadOnlyList<string> GetSheetNames(Stream stream);

    /// <summary>扫描每个 sheet 前 maxScanRows 行，收集全部非空文本，供格式匹配。</summary>
    WorkbookSignature ReadSignature(Stream stream, int maxScanRows = 10);

    /// <summary>
    /// 表头行 = 第一行同时含有 requiredColumns 全部名称的行；twoRowHeader 时其上一行为分组表头，表头单元格为空处取分组表头名（概况 sheet），
    /// 没有单行表头时也接受「本行 + 上一行补空格」合起来才齐全的两行表头（合并版花名册）。
    /// sheet 不存在或找不到表头 → ImportFileFormatInvalid。
    /// </summary>
    WeComSheet ReadSheet(Stream stream, string sheetName, IReadOnlyCollection<string> requiredColumns, bool twoRowHeader = false);

    /// <summary>同 <see cref="ReadSheet"/>，另带每个单元格的颜色与外部链接（RawStyles）。</summary>
    WeComSheet ReadStyledSheet(Stream stream, string sheetName, IReadOnlyCollection<string> requiredColumns, bool twoRowHeader = false)
        => ReadSheet(stream, sheetName, requiredColumns, twoRowHeader);
}

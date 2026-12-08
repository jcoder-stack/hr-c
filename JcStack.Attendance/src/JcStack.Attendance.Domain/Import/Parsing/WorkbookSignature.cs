using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Import.Parsing;

/// <summary>工作簿签名：sheet 名与各 sheet 前若干行出现过的全部文本，格式类据此判断能否处理该文件。</summary>
public sealed record WorkbookSignature(IReadOnlyList<string> SheetNames, IReadOnlyDictionary<string, IReadOnlyList<string>> HeaderTextsBySheet)
{
    public bool HasSheetWithColumns(string sheetName, IEnumerable<string> columns)
        => HeaderTextsBySheet.TryGetValue(sheetName, out var texts) && columns.All(texts.Contains);
}

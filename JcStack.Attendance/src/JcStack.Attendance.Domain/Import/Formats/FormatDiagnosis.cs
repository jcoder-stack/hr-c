using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Import.Parsing;

namespace JcStack.Attendance.Import.Formats;

public static class FormatDiagnosis
{
    /// <summary>有固定 sheet 名的格式：名字对上就报缺哪几列；名字没对上而某个 sheet 列齐全，就说明是 sheet 名被改了。</summary>
    public static string? FixedSheet(WorkbookSignature signature, string sheetName, IReadOnlyCollection<string> required, ImportKind kind)
    {
        if (signature.HeaderTextsBySheet.TryGetValue(sheetName, out var texts))
        {
            var missing = required.Where(c => !texts.Contains(c)).ToList();
            return missing.Count == 0 ? null : $"sheet「{sheetName}」缺列：{string.Join("、", missing)}";
        }
        var renamed = signature.SheetNames.FirstOrDefault(n => signature.HasSheetWithColumns(n, required));
        return renamed == null ? null : $"sheet「{renamed}」的列与{ImportKindText.Of(kind)}导出一致，但 sheet 名不是「{sheetName}」，请不要改 sheet 名";
    }
}

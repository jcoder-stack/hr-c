using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

/// <summary>企微通讯录「标签」导出：表头前有几行填写须知，一行一个成员 × 标签。
/// 企微自己的导入格式允许一格用分号写多个标签，这里一并拆开。</summary>
[ExposeServices(typeof(IImportFileFormat))]
public class WeComTagFormat : IImportFileFormat<TagParseResult>, ITransientDependency
{
    public const string Sheet = "标签";
    public const string ColType = "类型";
    public const string ColId = "ID";
    public const string ColTag = "标签";
    private static readonly string[] Required = { ColType, ColId, ColTag };
    private static readonly char[] TagSeparators = { ';', '；' };

    public ImportKind Kind => ImportKind.Tag;
    public string Name => "WeCom.Tag";
    public string Expectation => $"sheet「{Sheet}」含列：{string.Join("、", Required)}";

    public bool Matches(WorkbookSignature signature) => signature.HasSheetWithColumns(Sheet, Required);

    public IReadOnlyList<string> SheetsUsed(WorkbookSignature signature) => new[] { Sheet };

    public TagParseResult Parse(IWeComFileReader reader, Stream stream)
    {
        var sheet = reader.ReadSheet(stream, Sheet, Required);
        var rows = new List<TagRow>();
        var errors = new List<ImportRowError>();
        foreach (var r in sheet.Rows)
        {
            var typeText = r.Get(ColType)?.Trim();
            TagMemberType? type = typeText switch { "成员" => TagMemberType.Employee, "部门" => TagMemberType.Department, _ => null };
            var id = r.Get(ColId)?.Trim();
            var account = type == TagMemberType.Employee ? id : null;
            if (type == null) { errors.Add(new ImportRowError(r.RowNo, null, account, $"类型无法识别：{typeText}")); continue; }
            if (string.IsNullOrEmpty(id)) { errors.Add(new ImportRowError(r.RowNo, null, null, "ID 为空")); continue; }

            var names = (r.Get(ColTag) ?? "").Split(TagSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.Ordinal).ToList();
            if (names.Count == 0) { errors.Add(new ImportRowError(r.RowNo, null, account, "标签为空")); continue; }
            if (names.FirstOrDefault(n => n.Length > AttendanceConsts.MaxNameLength) is { } tooLong)
            { errors.Add(new ImportRowError(r.RowNo, null, account, $"标签名超过 {AttendanceConsts.MaxNameLength} 字：{tooLong}")); continue; }

            rows.AddRange(names.Select(n => new TagRow(r.RowNo, type.Value, id, n)));
        }
        return new TagParseResult(rows, errors);
    }
}

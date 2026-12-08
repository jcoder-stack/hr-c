using System.Collections.Generic;
using System.IO;
using JcStack.Attendance.Import.Parsing;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

/// <summary>企微人事「离职记录」导出：同一账号离职→返聘→再离职会有多条，取舍交给导入器。</summary>
[ExposeServices(typeof(IImportFileFormat))]
public class WeComTerminationFormat : IImportFileFormat<TerminationParseResult>, ITransientDependency
{
    public const string Sheet = "离职记录_全部";
    public const string ColAccount = "账号";
    public const string ColLeaveDate = "离职日期";
    public const string ColName = "姓名";
    public const string ColDepartment = "离职时部门";
    public const string ColTitle = "离职时职位";
    private static readonly string[] Required = { ColAccount, ColLeaveDate };

    public ImportKind Kind => ImportKind.Termination;
    public string Name => "WeCom.Termination";
    public string Expectation => $"sheet「{Sheet}」含列：{string.Join("、", Required)}";

    public bool Matches(WorkbookSignature signature) => signature.HasSheetWithColumns(Sheet, Required);

    public IReadOnlyList<string> SheetsUsed(WorkbookSignature signature) => new[] { Sheet };

    public TerminationParseResult Parse(IWeComFileReader reader, Stream stream)
    {
        var sheet = reader.ReadSheet(stream, Sheet, Required);
        var rows = new List<TerminationRow>();
        var errors = new List<ImportRowError>();
        foreach (var r in sheet.Rows)
        {
            var account = r.Get(ColAccount);
            if (string.IsNullOrEmpty(account)) { errors.Add(new ImportRowError(r.RowNo, null, null, "账号为空")); continue; }
            var text = r.Get(ColLeaveDate);
            if (!WeComTimeParser.TryParseDate(text, out var date)) { errors.Add(new ImportRowError(r.RowNo, null, account, $"{ColLeaveDate}无法解析：{text}")); continue; }
            rows.Add(new TerminationRow(r.RowNo, account, date, Blank(r.Get(ColName)) ?? account, Blank(r.Get(ColDepartment)), Blank(r.Get(ColTitle))));
        }
        return new TerminationParseResult(rows, errors);
    }

    // 企微用 `--` 表示没填
    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) || value is "--" or "-" ? null : value;
}

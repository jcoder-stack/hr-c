using System.Collections.Generic;
using System.IO;
using JcStack.Attendance.Import.Parsing;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

/// <summary>企微人事「在职花名册」导出：第 1 行是分组表头，第 2 行才是列名；只有账号能对上员工（工号为空）。</summary>
[ExposeServices(typeof(IImportFileFormat))]
public class WeComRosterFormat : IImportFileFormat<RosterParseResult>, ITransientDependency
{
    public const string Sheet = "员工数据";
    public const string ColAccount = "帐号";
    public const string ColName = "姓名";
    public const string ColDepartment = "部门";
    public const string ColTitle = "职务";
    public const string ColHireDate = "入职日期";
    private static readonly string[] Required = { ColAccount, ColDepartment };

    public ImportKind Kind => ImportKind.Roster;
    public string Name => "WeCom.Roster";
    public string Expectation => $"sheet「{Sheet}」含列：{string.Join("、", Required)}";

    public bool Matches(WorkbookSignature signature) => signature.HasSheetWithColumns(Sheet, Required);

    public IReadOnlyList<string> SheetsUsed(WorkbookSignature signature) => new[] { Sheet };

    public RosterParseResult Parse(IWeComFileReader reader, Stream stream)
    {
        var sheet = reader.ReadSheet(stream, Sheet, Required);
        var rows = new List<RosterRow>();
        var errors = new List<ImportRowError>();
        foreach (var r in sheet.Rows)
        {
            var account = r.Get(ColAccount);
            if (string.IsNullOrEmpty(account)) { errors.Add(new ImportRowError(r.RowNo, null, null, "帐号为空")); continue; }

            System.DateOnly? hire = null;
            var hireText = r.Get(ColHireDate);
            if (!string.IsNullOrEmpty(hireText))
            {
                if (!WeComTimeParser.TryParseDate(hireText, out var parsed)) { errors.Add(new ImportRowError(r.RowNo, null, account, $"{ColHireDate}无法解析：{hireText}")); continue; }
                hire = parsed;
            }

            rows.Add(new RosterRow(r.RowNo, account, r.Get(ColName) ?? account, r.Get(ColDepartment), r.Get(ColTitle), hire));
        }
        return new RosterParseResult(rows, errors);
    }
}

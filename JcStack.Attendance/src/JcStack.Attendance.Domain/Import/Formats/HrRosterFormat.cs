using System.Collections.Generic;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

/// <summary>HR 自维护的月度花名册：第 1 行是「基本信息 / 劳动关系」分组，第 2 行才是列名（合并版工作簿里 序号 / 档案编号 / 姓名 留在第 1 行）；
/// sheet 名每月可能不同，按列名找 sheet。</summary>
[ExposeServices(typeof(IImportFileFormat))]
public class HrRosterFormat : IImportFileFormat<HrRosterParseResult>, ITransientDependency
{
    public const string ColArchiveNo = "档案编号";
    public const string ColName = "姓名";
    public const string ColGender = "性别";
    public const string ColFactory = "工厂";
    public const string ColDepartment1 = "一级部门";
    public const string ColDepartment2 = "二级部门";
    public const string ColDepartment3 = "三级部门";
    public const string ColTitle = "职务";
    public const string ColGrade = "职级";
    public const string ColGroup = "考勤组规则";
    public const string ColHireDate = "入职日期";
    public const string ColLeaveDate = "离职日期";
    public const string ColPayMonthly = "月薪";
    public const string ColPayGeneralHourly = "普工计时";
    public const string ColPayHourly = "计时";
    public const string ColPayPiece = "计件";
    public const string ColLaborEntity = "劳动关系主体";
    private static readonly string[] PayColumns = { ColPayMonthly, ColPayGeneralHourly, ColPayHourly, ColPayPiece };
    private static readonly string[] Required = { ColArchiveNo, ColName, ColGroup, ColHireDate, ColLeaveDate, ColDepartment1 };

    public ImportKind Kind => ImportKind.HrRoster;
    public string Name => "Hr.Roster";
    public string Expectation => $"任一 sheet 含列：{string.Join("、", Required)}";

    public bool Matches(WorkbookSignature signature) => FindSheet(signature) != null;

    private static string? FindSheet(WorkbookSignature signature)
        => signature.SheetNames.FirstOrDefault(name => signature.HasSheetWithColumns(name, Required));

    public IReadOnlyList<string> SheetsUsed(WorkbookSignature signature) => new[] { FindSheet(signature)! };

    public string? DiagnoseNearMiss(WorkbookSignature signature)
    {
        // 花名册没有固定 sheet 名：同时出现档案编号与姓名才像花名册，再报缺哪几列
        var sheet = signature.SheetNames.FirstOrDefault(n => signature.HeaderTextsBySheet.TryGetValue(n, out var t) && t.Contains(ColArchiveNo) && t.Contains(ColName));
        if (sheet == null) return null;
        var missing = Required.Where(c => !signature.HeaderTextsBySheet[sheet].Contains(c)).ToList();
        return $"sheet「{sheet}」像 HR 花名册，但缺列：{string.Join("、", missing)}";
    }

    public string? MatchWarning(WorkbookSignature signature)
    {
        var all = signature.SheetNames.Where(n => signature.HasSheetWithColumns(n, Required)).ToList();
        return all.Count > 1 ? $"使用 sheet「{all[0]}」，另有 {string.Join("、", all.Skip(1).Select(n => $"「{n}」"))} 也符合 HR 花名册，未使用" : null;
    }

    public HrRosterParseResult Parse(IWeComFileReader reader, Stream stream)
    {
        if (stream.CanSeek) stream.Position = 0;
        var sheetName = FindSheet(reader.ReadSignature(stream))
            ?? throw new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid).WithData("Reason", Expectation);
        if (stream.CanSeek) stream.Position = 0;
        var sheet = reader.ReadSheet(stream, sheetName, Required, twoRowHeader: true);

        var hasPayColumns = PayColumns.Any(sheet.Columns.Contains);
        var hasLaborEntityColumn = sheet.Columns.Contains(ColLaborEntity);
        var rows = new List<HrRosterRow>();
        var errors = new List<ImportRowError>();
        foreach (var r in sheet.Rows)
        {
            var archiveNo = Value(r.Get(ColArchiveNo));
            var name = Value(r.Get(ColName));
            // 表尾常有空行：档案号与姓名都空的行不算错误
            if (archiveNo == null && name == null) continue;
            if (name == null) { errors.Add(new ImportRowError(r.RowNo, null, archiveNo, "姓名为空")); continue; }
            // 档案号只做记录，不必填：缺档案号的行照常导入

            var hireText = Value(r.Get(ColHireDate));
            if (!WeComTimeParser.TryParseDate(hireText, out var hire))
            { errors.Add(new ImportRowError(r.RowNo, null, archiveNo, $"{ColHireDate}为空或无法解析：{hireText}")); continue; }

            System.DateOnly? leave = null;
            var leaveText = Value(r.Get(ColLeaveDate));
            if (leaveText != null)
            {
                if (!WeComTimeParser.TryParseDate(leaveText, out var parsedLeave))
                { errors.Add(new ImportRowError(r.RowNo, null, archiveNo, $"{ColLeaveDate}无法解析：{leaveText}")); continue; }
                if (parsedLeave < hire)
                { errors.Add(new ImportRowError(r.RowNo, null, archiveNo, $"离职日期早于入职日期：{parsedLeave:yyyy-MM-dd} < {hire:yyyy-MM-dd}")); continue; }
                leave = parsedLeave;
            }

            // 空的层级跳过而不是截断：一级为「/」、二级有值的人按二级挂到公司下，全空的挂在公司下，不能落成没有部门
            var levels = new[] { ColDepartment1, ColDepartment2, ColDepartment3 }.Select(c => Value(r.Get(c))).ToList();
            var segments = levels.Where(v => v != null).Select(v => v!).ToList();

            rows.Add(new HrRosterRow(r.RowNo, archiveNo, name, Value(r.Get(ColGender)), Value(r.Get(ColFactory)), segments,
                Value(r.Get(ColTitle)), Value(r.Get(ColGrade)), Value(r.Get(ColGroup)), hire, leave, FirstLevelDepartmentEmpty: levels[0] == null,
                MiddleLevelDepartmentEmpty: levels[0] != null && levels[1] == null && levels[2] != null,
                PayMark: hasPayColumns ? HrRosterPayMark.Resolve(Value(r.Get(ColPayMonthly)), Value(r.Get(ColPayGeneralHourly)), Value(r.Get(ColPayHourly)), Value(r.Get(ColPayPiece))) : null,
                LaborEntity: hasLaborEntityColumn ? Value(r.Get(ColLaborEntity)) : null, HasLaborEntityColumn: hasLaborEntityColumn));
        }
        return new HrRosterParseResult(rows, errors);
    }

    /// <summary>HR 用「/」表示没有这一级、用 #N/A 表示公式没查到，两者都等于空。</summary>
    private static string? Value(string? text)
    {
        var t = text?.Trim();
        return string.IsNullOrEmpty(t) || t == "/" || t == "#N/A" ? null : t;
    }
}

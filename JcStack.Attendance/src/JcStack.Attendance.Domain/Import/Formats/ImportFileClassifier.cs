using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.OvertimeMachine;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

public sealed record RecognizedPart(ImportKind Kind, string Sheet, IReadOnlyList<string> AuxiliarySheets, string? Warning);

public sealed record FileClassification(FileRecognition Recognition, IReadOnlyList<RecognizedPart> Parts, IReadOnlyList<string> SheetNames, IReadOnlyList<string> UnusedSheets, string? Message)
{
    public static FileClassification Unreadable(string message) => new(FileRecognition.Unreadable, Array.Empty<RecognizedPart>(), Array.Empty<string>(), Array.Empty<string>(), message);
}

/// <summary>判一个文件是哪几种导入。完全复用各格式的自判，批量导入与单文件导入对同一文件的结论一致；
/// 说明文本只写 sheet 名与列名，不抄签名里扫到的单元格内容（可能是姓名、请假事由）。</summary>
public class ImportFileClassifier : ITransientDependency
{
    private readonly IReadOnlyList<IImportFileFormat> _formats;
    private readonly IWeComFileReader _reader;
    private readonly OvertimeMachineWorkbookReader _machineReader;
    private readonly FrontlineWorkbookReader _frontlineReader;

    public ImportFileClassifier(IEnumerable<IImportFileFormat> formats, IWeComFileReader reader,
        OvertimeMachineWorkbookReader machineReader, FrontlineWorkbookReader frontlineReader)
    {
        _formats = formats.ToList();
        _reader = reader;
        _machineReader = machineReader;
        _frontlineReader = frontlineReader;
    }

    public virtual FileClassification Classify(string fileName, byte[] content)
    {
        var isXls = fileName.EndsWith(".xls", StringComparison.OrdinalIgnoreCase);
        if (!isXls && !fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) return FileClassification.Unreadable("只支持 .xlsx 与 .xls");
        if (content.LongLength > AttendanceConsts.MaxImportFileBytes)
            return FileClassification.Unreadable($"文件超过 {AttendanceConsts.MaxImportFileBytes / 1024 / 1024} MB");
        if (isXls)
            return TryOvertimeMachine(content, fileName, Array.Empty<string>()) ?? FileClassification.Unreadable("无法识别：.xls 只支持弹性时长打卡");
        WorkbookSignature signature;
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            signature = _reader.ReadSignature(stream);
        }
        catch (BusinessException ex) when (ex.Code == AttendanceErrorCodes.ImportTooManySheets)
        {
            return FileClassification.Unreadable($"工作表超过 {AttendanceConsts.MaxImportSheets} 个");
        }
        catch (Exception)
        {
            // 损坏、加密或根本不是 zip 时 MiniExcel 抛的异常类型不固定；这里只需要知道「打不开」
            return FileClassification.Unreadable("文件无法打开：不是有效的 .xlsx，或已加密");
        }
        var result = ClassifySignature(signature);
        if (result.Recognition != FileRecognition.Unrecognized) return result;
        var machine = TryOvertimeMachine(content, signature.SheetNames.FirstOrDefault() ?? fileName, signature.SheetNames);
        if (machine != null) return machine;
        var clerk = TryFrontlineSheet(content, signature.SheetNames, out var reasons);
        if (clerk != null) return clerk;
        return reasons.Count == 0 ? result : result with { Message = $"{result.Message}；按文员表读：{string.Join("；", reasons)}" };
    }

    private FileClassification? TryOvertimeMachine(byte[] content, string sheet, IReadOnlyList<string> sheetNames)
    {
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            OvertimeMachineSheetParser.Parse(_machineReader.Read(stream));
        }
        catch (Exception)
        {
            // 读法抛什么都只表示「不是这种文件」，交给下一种读法或原结论
            return null;
        }
        return ByReader(ImportKind.OvertimeMachine, sheet, sheetNames);
    }

    /// <summary>读得出文员表但没有可用的表时，<paramref name="reasons"/> 给出每张表最近的原因（只含表名与原因）。</summary>
    private FileClassification? TryFrontlineSheet(byte[] content, IReadOnlyList<string> sheetNames, out List<string> reasons)
    {
        reasons = new List<string>();
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            var sheets = _frontlineReader.Read(stream);
            if (sheets.Any(s => s.Problem == null && s.Month != null && s.People.Count > 0))
                return ByReader(ImportKind.FrontlineSheet, sheetNames.FirstOrDefault() ?? string.Empty, sheetNames);
            foreach (var sheet in sheets)
            {
                var reason = FrontlineSheetFiles.SkipReason(sheet, sheet.Month ?? default);
                if (reason != null) reasons.Add($"表「{sheet.SheetName}」：{reason}");
            }
            return null;
        }
        catch (Exception)
        {
            reasons.Clear();
            return null;
        }
    }

    private static FileClassification ByReader(ImportKind kind, string sheet, IReadOnlyList<string> sheetNames)
        => new(FileRecognition.Recognized, new[] { new RecognizedPart(kind, sheet, Array.Empty<string>(), null) }, sheetNames,
            sheetNames.Where(n => n != sheet).ToList(), null);

    public virtual FileClassification ClassifySignature(WorkbookSignature signature)
    {
        var matched = _formats.Where(f => f.Matches(signature)).ToList();
        var importable = matched.Where(f => f.Kind.IsBulkImportable()).OrderBy(f => f.Kind.BulkOrder()).ToList();
        if (importable.Count > 0)
        {
            var parts = importable.Select(f =>
            {
                var used = f.SheetsUsed(signature);
                return new RecognizedPart(f.Kind, used[0], used.Skip(1).ToList(), f.MatchWarning(signature));
            }).ToList();
            var usedSheets = parts.SelectMany(p => p.AuxiliarySheets.Prepend(p.Sheet)).ToHashSet();
            return new FileClassification(FileRecognition.Recognized, parts, signature.SheetNames, signature.SheetNames.Where(n => !usedSheets.Contains(n)).ToList(), null);
        }
        if (matched.Count > 0)
            return new FileClassification(FileRecognition.RetiredKind, Array.Empty<RecognizedPart>(), signature.SheetNames, signature.SheetNames,
                $"这是{string.Join("、", matched.Select(f => ImportKindText.Of(f.Kind)))}导出，此类上传已停用，员工、部门与在离职由 HR 花名册维护");

        var nearMiss = _formats.Where(f => f.Kind.IsBulkImportable()).Select(f => f.DiagnoseNearMiss(signature)).OfType<string>().ToList();
        if (nearMiss.Count > 0)
            return new FileClassification(FileRecognition.Incomplete, Array.Empty<RecognizedPart>(), signature.SheetNames, signature.SheetNames, string.Join("；", nearMiss));

        return new FileClassification(FileRecognition.Unrecognized, Array.Empty<RecognizedPart>(), signature.SheetNames, signature.SheetNames,
            $"实际 sheet：{string.Join("、", signature.SheetNames)}；可导入的种类及期望的 sheet 与列见导入指南");
    }
}

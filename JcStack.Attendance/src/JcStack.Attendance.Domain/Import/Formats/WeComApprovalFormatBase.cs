using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;

namespace JcStack.Attendance.Import.Formats;

/// <summary>企微「审批数据导出」公共部分：第 1 行表头，公共列固定；子类给出 sheet 名、专有列与正文解析。</summary>
public abstract class WeComApprovalFormatBase<TRow> : IImportFileFormat<ApprovalParseResult<TRow>> where TRow : IApprovalRow
{
    protected static class Common
    {
        public const string ApprovalNo = "审批编号", SubmittedAt = "提交时间", CompletedAt = "完成时间", Applicant = "申请人", ApplicantAccount = "申请人账号",
            ApprovalStatus = "当前审批状态", Remark = "备注", StartTime = "开始时间", EndTime = "结束时间", ApprovalFlow = "审批流程";
        public static readonly string[] Required = { ApprovalNo, ApplicantAccount, ApprovalStatus };
    }

    public abstract ImportKind Kind { get; }
    public abstract string Name { get; }
    protected abstract string SheetName { get; }
    protected abstract string ReasonColumn { get; }
    /// <summary>专有必需列（公共列自动并入）。</summary>
    protected abstract string[] BodyRequired { get; }

    protected IReadOnlyList<string> Required => Common.Required.Concat(BodyRequired).Distinct().ToList();
    public string Expectation => $"sheet「{SheetName}」含列：{string.Join("、", Required)}";

    public virtual bool Matches(WorkbookSignature signature) => signature.HasSheetWithColumns(SheetName, Required);

    public IReadOnlyList<string> SheetsUsed(WorkbookSignature signature) => new[] { SheetName };

    public string? DiagnoseNearMiss(WorkbookSignature signature) => FormatDiagnosis.FixedSheet(signature, SheetName, Required, Kind);

    public ApprovalParseResult<TRow> Parse(IWeComFileReader reader, Stream stream)
    {
        var sheet = reader.ReadSheet(stream, SheetName, Required);
        var rows = new List<TRow>(); var errors = new List<ImportRowError>();
        foreach (var r in sheet.Rows)
        {
            if (!TryParseHead(r, out var head, out var headError)) { errors.Add(headError!); continue; }
            var bodyError = ParseBody(r, head, out var row);
            if (bodyError != null) errors.Add(new ImportRowError(head.RowNo, head.ExternalRecordId, head.Account, bodyError));
            else rows.Add(row!);
        }
        return new ApprovalParseResult<TRow>(rows, errors);
    }

    /// <summary>返回 null 表示成功并输出 row；否则为错误消息。</summary>
    protected abstract string? ParseBody(WeComSheetRow r, ApprovalHead head, out TRow? row);

    private bool TryParseHead(WeComSheetRow row, out ApprovalHead head, out ImportRowError? error)
    {
        head = null!; error = null;
        var no = row.Get(Common.ApprovalNo);
        var account = row.Get(Common.ApplicantAccount);
        if (string.IsNullOrEmpty(no)) { error = new ImportRowError(row.RowNo, null, account, "审批编号为空"); return false; }
        if (string.IsNullOrEmpty(account)) { error = new ImportRowError(row.RowNo, no, null, "申请人账号为空"); return false; }
        if (!WeComTimeParser.TryParseApprovalStatus(row.Get(Common.ApprovalStatus), out var status))
        { error = new ImportRowError(row.RowNo, no, account, $"审批状态无法识别：{row.Get(Common.ApprovalStatus)}"); return false; }
        DateTime? submitted = WeComTimeParser.TryParseDateTime(row.Get(Common.SubmittedAt), out var s) ? s : null;
        DateTime? completed = WeComTimeParser.TryParseDateTime(row.Get(Common.CompletedAt), out var c) ? c : null;
        // 审批流程列只在部分导出模板里有，缺列时 Get 返回 null，不作为必需列
        head = new ApprovalHead(row.RowNo, no, account, row.Get(Common.Applicant) ?? account, status, submitted, completed,
            row.Get(ReasonColumn), row.Get(Common.Remark), row.Get(Common.ApprovalFlow));
        return true;
    }
}

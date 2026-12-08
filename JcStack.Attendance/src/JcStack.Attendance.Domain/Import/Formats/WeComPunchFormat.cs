using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Punch;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

/// <summary>企微「打卡记录导出」（2026-08 版式）：sheet「打卡详情」每槽位一行；sheet「概况统计与打卡明细」取 所属规则/班次 快照。</summary>
[ExposeServices(typeof(IImportFileFormat))]
public class WeComPunchFormat : IImportFileFormat<PunchParseResult>, ITransientDependency
{
    public const string DetailSheet = "打卡详情";
    public const string SummarySheet = "概况统计与打卡明细";

    private static class Col
    {
        public const string Date = "日期", Name = "姓名", Account = "账号", Department = "部门", RuleName = "所属规则", PunchType = "打卡类型",
            ActualTime = "实际打卡时间", PunchStatus = "打卡状态", SummaryTime = "时间", ShiftText = "班次", RequestText = "假勤申请";
    }

    private static readonly string[] DetailRequired = { Col.Date, Col.Account, Col.PunchType, Col.ActualTime, Col.PunchStatus };
    private static readonly string[] SummaryRequired = { Col.RuleName, Col.ShiftText };

    public ImportKind Kind => ImportKind.Punch;
    public string Name => "WeCom.Punch.2026-08";
    public string Expectation => $"sheet「{DetailSheet}」含列：{string.Join("、", DetailRequired)}";

    public bool Matches(WorkbookSignature signature) => signature.HasSheetWithColumns(DetailSheet, DetailRequired);

    public IReadOnlyList<string> SheetsUsed(WorkbookSignature signature)
        => signature.SheetNames.Contains(SummarySheet) ? new[] { DetailSheet, SummarySheet } : new[] { DetailSheet };

    public string? DiagnoseNearMiss(WorkbookSignature signature) => FormatDiagnosis.FixedSheet(signature, DetailSheet, DetailRequired, Kind);

    /// <summary>企微给「这个槽位不用打卡」的状态写成「无需打卡（请假）」一类。它是企微的词汇，不是我们的口径——
    /// 认不出来的一律当作人确实没打，宁可少说一句「这是请假」，也不替企微下结论。</summary>
    public static bool IsNoPunchRequired(string? punchStatus)
        => punchStatus is not null && punchStatus.TrimStart().StartsWith(NoPunchRequiredPrefix, StringComparison.Ordinal);

    private const string NoPunchRequiredPrefix = "无需打卡";

    public PunchParseResult Parse(IWeComFileReader reader, Stream stream)
    {
        var detail = reader.ReadStyledSheet(stream, DetailSheet, DetailRequired);
        var summary = reader.GetSheetNames(stream).Contains(SummarySheet) ? reader.ReadStyledSheet(stream, SummarySheet, SummaryRequired, twoRowHeader: true) : null;

        var rows = new List<PunchRow>();
        var errors = new List<ImportRowError>();
        foreach (var r in detail.Rows)
        {
            var account = r.Get(Col.Account);
            if (string.IsNullOrEmpty(account)) { errors.Add(new ImportRowError(r.RowNo, null, null, "账号为空")); continue; }
            if (!WeComTimeParser.TryParseDate(r.Get(Col.Date), out var date)) { errors.Add(new ImportRowError(r.RowNo, null, account, $"日期无法解析：{r.Get(Col.Date)}")); continue; }
            var actual = r.Get(Col.ActualTime);
            System.TimeSpan? time = null; var nextDay = false;
            if (actual != null && actual != "--")
            {
                if (!WeComTimeParser.TryParseClock(actual, out var t, out nextDay)) { errors.Add(new ImportRowError(r.RowNo, null, account, $"实际打卡时间无法解析：{actual}")); continue; }
                time = t;
            }
            rows.Add(new PunchRow(r.RowNo, account, r.Get(Col.Name) ?? account, r.Get(Col.Department), Dash(r.Get(Col.RuleName)),
                r.Get(Col.PunchType) ?? "", date, time, nextDay, r.Get(Col.PunchStatus), Dash(r.Get(Col.RequestText))));
        }

        var snapshots = new List<PunchSnapshotRow>();
        if (summary != null)
            foreach (var r in summary.Rows)
            {
                var account = r.Get(Col.Account);
                if (string.IsNullOrEmpty(account) || !WeComTimeParser.TryParseDate(r.Get(Col.SummaryTime), out var date)) continue;
                snapshots.Add(new PunchSnapshotRow(account, date, Dash(r.Get(Col.RuleName)), Dash(r.Get(Col.ShiftText))));
            }

        var offset = detail.Preamble.Select(WeComTimeParser.ParseUtcOffsetHours).FirstOrDefault(o => o.HasValue);
        var raw = RawRows(detail, WeComRawSheet.Detail, Col.Date);
        if (summary != null) raw.AddRange(RawRows(summary, WeComRawSheet.Summary, Col.SummaryTime));
        return new PunchParseResult(rows, errors, snapshots, offset, raw);
    }

    private static List<WeComRawRow> RawRows(WeComSheet sheet, WeComRawSheet kind, string dateColumn)
    {
        var result = new List<WeComRawRow>();
        if (sheet.RawColumns is not { } columns) return result;
        foreach (var r in sheet.Rows)
        {
            var account = r.Get(Col.Account);
            if (string.IsNullOrEmpty(account) || r.RawValues is not { } values || !WeComTimeParser.TryParseDate(r.Get(dateColumn), out var date)) continue;
            result.Add(new WeComRawRow(kind, r.RowNo, account, date, columns.Select((c, i) => new WeComRawCell(c.Group, c.Name, values[i], r.RawStyles?[i]?.Tone, r.RawStyles?[i]?.Link)).ToList()));
        }
        return result;
    }

    private static string? Dash(string? s) => s == "--" ? null : s;
}

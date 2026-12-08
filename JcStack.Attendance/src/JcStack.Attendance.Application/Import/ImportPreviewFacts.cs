using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Import.Parsing;

namespace JcStack.Attendance.Import;

/// <summary>从解析结果里取预览要的几个数：行数、数据区间、打卡最多的那个自然月、审批最晚完成时间。只读解析结果，不碰数据库。</summary>
public static class ImportPreviewFacts
{
    public static ItemPreview Of(ImportParseResultBase parsed, DateOnly? month)
    {
        var errors = parsed.Errors.Count;
        switch (parsed)
        {
            case PunchParseResult p:
                var dominant = p.Rows.GroupBy(r => new DateOnly(r.Date.Year, r.Date.Month, 1)).OrderByDescending(g => g.Count()).Select(g => (DateOnly?)g.Key).FirstOrDefault();
                return new ItemPreview(p.Rows.Count + errors, Min(p.Rows.Select(r => r.Date)), Max(p.Rows.Select(r => r.Date)), errors, null, dominant);
            case ScheduleParseResult s:
                return new ItemPreview(s.Rows.Count + errors, Min(s.Rows.Select(r => r.From)), Max(s.Rows.Select(r => r.To)), errors, null, null);
            case HrRosterParseResult r:
                var (from, to) = BulkImportTaskItem.RosterRange(month);
                return new ItemPreview(r.Rows.Count + errors, from, to, errors, null, null);
            case OvertimeParseResult o:
                return new ItemPreview(o.Rows.Count + errors, Min(o.Rows.Select(r => r.Date)), Max(o.Rows.Select(r => r.Date)), errors, null, null);
            default:
                var approvals = ApprovalRows(parsed);
                var ranges = approvals.Select(ApprovalRowRange.Of).ToList();
                return new ItemPreview(approvals.Count + errors, Min(ranges.Select(x => x.From)), Max(ranges.Select(x => x.To)), errors,
                    approvals.Select(a => a.Head.CompletedLocal).Max(), null);
        }
    }

    private static IReadOnlyList<IApprovalRow> ApprovalRows(ImportParseResultBase parsed) => parsed switch
    {
        ApprovalParseResult<LeaveRow> x => x.Rows.Cast<IApprovalRow>().ToList(),
        ApprovalParseResult<OutingRow> x => x.Rows.Cast<IApprovalRow>().ToList(),
        ApprovalParseResult<BusinessTripRow> x => x.Rows.Cast<IApprovalRow>().ToList(),
        ApprovalParseResult<MakeupRow> x => x.Rows.Cast<IApprovalRow>().ToList(),
        _ => throw new ArgumentOutOfRangeException(nameof(parsed), parsed.GetType().Name)
    };

    private static DateOnly? Min(IEnumerable<DateOnly> dates) => dates.Select(d => (DateOnly?)d).Min();
    private static DateOnly? Max(IEnumerable<DateOnly> dates) => dates.Select(d => (DateOnly?)d).Max();
}

using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Import.Parsing;

namespace JcStack.Attendance.Import;

/// <summary>审批行覆盖的日期区间；补卡取补卡日期。</summary>
public static class ApprovalRowRange
{
    public static (DateOnly From, DateOnly To) Of(IApprovalRow row) => row switch
    {
        LeaveRow r => (r.DateFrom, r.DateTo),
        OutingRow r => (DateOnly.FromDateTime(r.StartLocal), DateOnly.FromDateTime(r.EndLocal)),
        BusinessTripRow r => (r.DateFrom, r.DateTo),
        MakeupRow r => (r.Date, r.Date),
        _ => throw new ArgumentOutOfRangeException(nameof(row), row.GetType().Name)
    };

    /// <summary>这次新增、更新或撤销的单子的真实日期区间。没动过的行不算：它们不会让任何日子的结果过时。</summary>
    public static IReadOnlyList<(DateOnly From, DateOnly To)> OfChanged(ImportParseResultBase parsed, IEnumerable<ImportOutcome> outcomes)
    {
        var changed = outcomes.Where(o => o.Action is ImportAction.Created or ImportAction.Updated or ImportAction.Revoked)
            .Select(o => o.ExternalRecordId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        IEnumerable<IApprovalRow> rows = parsed switch
        {
            ApprovalParseResult<LeaveRow> p => p.Rows.Cast<IApprovalRow>(),
            ApprovalParseResult<OutingRow> p => p.Rows.Cast<IApprovalRow>(),
            ApprovalParseResult<BusinessTripRow> p => p.Rows.Cast<IApprovalRow>(),
            ApprovalParseResult<MakeupRow> p => p.Rows.Cast<IApprovalRow>(),
            _ => Array.Empty<IApprovalRow>()
        };
        return rows.Where(r => changed.Contains(r.ExternalRecordId)).Select(Of).ToList();
    }
}

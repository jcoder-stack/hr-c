using System;
using System.Collections.Generic;
using JcStack.Attendance.Correction.BulkMakeup;

namespace JcStack.Attendance.Correction.BulkExcuse;

/// <param name="Accounts">企微账号 → 员工。</param>
/// <param name="Finding">此刻的旷工日（重新判过的）。</param>
public sealed record BulkExcuseContext(string PeriodCode, DateOnly PeriodFrom, DateOnly PeriodTo, bool PeriodClosed,
    IReadOnlyDictionary<string, Guid> Accounts, AbsentDayFinding Finding);

/// <summary>要豁免旷工的一天。</summary>
public sealed record BulkExcuseDay(int Row, Guid EmployeeId, DateOnly Date, string Reason);

public sealed record BulkExcuseSkip(int Row, string Account, DateOnly Date, BulkExcuseSkipReason Reason);

/// <param name="Row">null 表示整份文件的问题。</param>
public sealed record BulkExcuseError(int? Row, string? Account, DateOnly? Date, string? Column, BulkExcuseErrorKind Kind, string Message);

public sealed record BulkExcusePlan(IReadOnlyList<BulkExcuseDay> Days, IReadOnlyList<BulkExcuseSkip> Skipped, IReadOnlyList<BulkExcuseError> Errors);

/// <summary>把 HR 填好的豁免表对照此刻的旷工日逐行判定：将豁免、跳过（导出后情况变了）、错误。预览与导入都调它，导入不信预览的结果。</summary>
public static class BulkExcuseImport
{
    public static BulkExcusePlan Validate(IReadOnlyList<BulkExcuseRow> rows, BulkExcuseContext context)
    {
        var days = new List<BulkExcuseDay>();
        var skipped = new List<BulkExcuseSkip>();
        var errors = new List<BulkExcuseError>();
        if (context.PeriodClosed)
            errors.Add(new BulkExcuseError(null, null, null, null, BulkExcuseErrorKind.PeriodClosed, $"周期 {context.PeriodCode} 已封账，不能再豁免"));

        var listed = new HashSet<(Guid, DateOnly)>();
        foreach (var day in context.Finding.Listed) listed.Add((day.EmployeeId, day.Date));
        var seenRows = new Dictionary<(Guid, DateOnly), int>();
        foreach (var row in rows)
        {
            void Error(DateOnly? date, string? column, BulkExcuseErrorKind kind, string message) => errors.Add(new BulkExcuseError(row.Row, row.Account, date, column, kind, message));

            var date = BulkMakeupTime.ParseDate(row.Date);
            var employeeId = row.Account.Length > 0 ? context.Accounts.GetValueOrDefault(row.Account) : Guid.Empty;
            if (employeeId == Guid.Empty)
                Error(date, BulkExcuseSheet.Account, BulkExcuseErrorKind.UnknownAccount, row.Account.Length == 0 ? "企微账号为空" : $"认不出企微账号 {row.Account}");
            if (date == null)
            {
                Error(null, BulkExcuseSheet.Date, BulkExcuseErrorKind.InvalidDate, $"日期要写成 {BulkMakeupSheet.DateFormat}");
                continue;
            }
            if (date < context.PeriodFrom || date > context.PeriodTo)
            {
                Error(date, BulkExcuseSheet.Date, BulkExcuseErrorKind.DateOutOfPeriod, $"日期不在周期 {context.PeriodCode} 内");
                continue;
            }
            if (employeeId == Guid.Empty) continue;
            if (seenRows.TryGetValue((employeeId, date.Value), out var first))
            {
                Error(date, BulkExcuseSheet.Date, BulkExcuseErrorKind.DuplicateRow, $"与第 {first} 行是同一人同一天");
                continue;
            }
            seenRows[(employeeId, date.Value)] = row.Row;

            var confirm = BulkMakeupSheet.Text(row.Confirm);
            if (confirm.Length == 0) continue;
            if (confirm != BulkExcuseSheet.Yes)
            {
                Error(date, BulkExcuseSheet.Confirm, BulkExcuseErrorKind.InvalidConfirm, $"只能填「{BulkExcuseSheet.Yes}」或留空");
                continue;
            }
            if (row.Remark.Length < AttendanceConsts.MinCorrectionReasonLength)
            {
                Error(date, BulkExcuseSheet.Remark, BulkExcuseErrorKind.RemarkTooShort, $"确认豁免就要写备注，至少 {AttendanceConsts.MinCorrectionReasonLength} 个字");
                continue;
            }

            if (listed.Contains((employeeId, date.Value)))
                days.Add(new BulkExcuseDay(row.Row, employeeId, date.Value, row.Remark));
            else
                skipped.Add(new BulkExcuseSkip(row.Row, row.Account, date.Value,
                    context.Finding.Concluded.Contains((employeeId, date.Value)) ? BulkExcuseSkipReason.AlreadyConcluded : BulkExcuseSkipReason.NoLongerAbsent));
        }
        return new BulkExcusePlan(days, skipped, errors);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Correction.BulkMakeup;

/// <param name="Accounts">企微账号 → 员工。</param>
/// <param name="Listed">此刻仍要补卡的日子（重新判过的）。</param>
/// <param name="ExistingMinutesUtc">文件里这些人周期内已有打卡的时刻（UTC，截到分钟）。</param>
public sealed record BulkMakeupContext(string PeriodCode, DateOnly PeriodFrom, DateOnly PeriodTo, bool PeriodClosed,
    IReadOnlyDictionary<string, Guid> Accounts, IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), MissingCardDay> Listed,
    IReadOnlyDictionary<Guid, HashSet<DateTime>> ExistingMinutesUtc, TimeZoneInfo Zone);

/// <summary>要补的一张卡；<see cref="Date"/> 是这一行的日期，卡本身可能在次日。</summary>
public sealed record BulkMakeupCard(int Row, Guid EmployeeId, DateOnly Date, int Segment, PunchType Side, DateTime Local, DateTime Utc, bool CountAsMakeup, string Reason);

public sealed record BulkMakeupSkip(int Row, string Account, DateOnly Date, string Column, BulkMakeupSkipReason Reason);

/// <param name="Row">null 表示整份文件的问题。</param>
public sealed record BulkMakeupError(int? Row, string? Account, DateOnly? Date, string? Column, BulkMakeupErrorKind Kind, string Message);

public sealed record BulkMakeupPlan(IReadOnlyList<BulkMakeupCard> Cards, IReadOnlyList<BulkMakeupSkip> Skipped, IReadOnlyList<BulkMakeupError> Errors);

/// <summary>把 HR 填好的补卡表对照此刻的缺卡逐格判定：将补、跳过（导出后情况变了）、错误。预览与导入都调它，导入不信预览的结果。</summary>
public static class BulkMakeupImport
{
    public static BulkMakeupPlan Validate(IReadOnlyList<BulkMakeupRow> rows, BulkMakeupContext context)
    {
        var cards = new List<BulkMakeupCard>();
        var skipped = new List<BulkMakeupSkip>();
        var errors = new List<BulkMakeupError>();
        if (context.PeriodClosed)
            errors.Add(new BulkMakeupError(null, null, null, null, BulkMakeupErrorKind.PeriodClosed, $"周期 {context.PeriodCode} 已封账，不能再补卡"));

        var seenRows = new Dictionary<(Guid, DateOnly), int>();
        var planned = new HashSet<(Guid, DateTime)>();
        foreach (var row in rows)
        {
            void Error(DateOnly? date, string? column, BulkMakeupErrorKind kind, string message) => errors.Add(new BulkMakeupError(row.Row, row.Account, date, column, kind, message));

            var date = BulkMakeupTime.ParseDate(row.Date);
            var employeeId = row.Account.Length > 0 ? context.Accounts.GetValueOrDefault(row.Account) : Guid.Empty;
            if (employeeId == Guid.Empty)
                Error(date, BulkMakeupSheet.Account, BulkMakeupErrorKind.UnknownAccount, row.Account.Length == 0 ? "企微账号为空" : $"认不出企微账号 {row.Account}");
            if (date == null)
            {
                Error(null, BulkMakeupSheet.Date, BulkMakeupErrorKind.InvalidDate, $"日期要写成 {BulkMakeupSheet.DateFormat}");
                continue;
            }
            if (date < context.PeriodFrom || date > context.PeriodTo)
            {
                Error(date, BulkMakeupSheet.Date, BulkMakeupErrorKind.DateOutOfPeriod, $"日期不在周期 {context.PeriodCode} 内");
                continue;
            }
            if (employeeId == Guid.Empty) continue;
            if (seenRows.TryGetValue((employeeId, date.Value), out var first))
            {
                Error(date, BulkMakeupSheet.Date, BulkMakeupErrorKind.DuplicateRow, $"与第 {first} 行是同一人同一天");
                continue;
            }
            seenRows[(employeeId, date.Value)] = row.Row;

            var count = BulkMakeupSheet.Text(row.CountAsMakeup) switch
            {
                "" or BulkMakeupSheet.No => false,
                BulkMakeupSheet.Yes => true,
                _ => (bool?)null
            };
            if (count == null)
                Error(date, BulkMakeupSheet.CountAsMakeup, BulkMakeupErrorKind.InvalidCountAsMakeup, $"只能填「{BulkMakeupSheet.Yes}」「{BulkMakeupSheet.No}」或留空");

            var listed = context.Listed.GetValueOrDefault((employeeId, date.Value));
            var rowCards = new List<BulkMakeupCard>();
            foreach (var cell in row.Cards)
            {
                var text = BulkMakeupSheet.Text(cell.Value);
                if (text.Length == 0 || text == BulkMakeupSheet.NotNeeded) continue;
                var slot = listed?.Find(cell.Segment, cell.Side);
                if (cell.Value is string && text.StartsWith(BulkMakeupSheet.PunchedPrefix, StringComparison.Ordinal))
                {
                    // 导出时这张卡已有；此刻还是这张卡就原样放过，此刻卡没了或换了班也不算 HR 改的
                    if (slot is { State: MakeupCardState.Punched, PunchedLocal: { } punched } && Normalize(text) != Normalize(BulkMakeupSheet.PunchedText(punched, date.Value)))
                        Error(date, cell.Column, BulkMakeupErrorKind.SystemCellChanged, $"「{BulkMakeupSheet.PunchedPrefix}」的格子被改了，应为「{BulkMakeupSheet.PunchedText(punched, date.Value)}」");
                    continue;
                }

                var (local, timeError) = BulkMakeupTime.Parse(cell.Value, date.Value);
                if (timeError is { } kind)
                {
                    Error(date, cell.Column, kind, kind == BulkMakeupErrorKind.TimeOutOfDay
                        ? $"「{text}」不是这一天或次日"
                        : $"「{text}」认不出，要写成 HH:mm、{BulkMakeupSheet.NextDay} HH:mm 或 {BulkMakeupSheet.DateFormat} HH:mm");
                    continue;
                }

                if (listed == null) { Skip(BulkMakeupSkipReason.DayNotListed); continue; }
                if (slot == null)
                {
                    Error(date, cell.Column, BulkMakeupErrorKind.SystemCellChanged, $"班次没有这一段，这一格应为「{BulkMakeupSheet.NotNeeded}」");
                    continue;
                }
                if (slot.State == MakeupCardState.Punched) { Skip(BulkMakeupSkipReason.AlreadyPunched); continue; }
                if (slot.State == MakeupCardState.NotNeeded) { Skip(BulkMakeupSkipReason.NoLongerMissing); continue; }

                var utc = TruncateToMinute(LocalTime.ToUtc(local!.Value, context.Zone));
                if ((context.ExistingMinutesUtc.TryGetValue(employeeId, out var existing) && existing.Contains(utc)) || !planned.Add((employeeId, utc)))
                {
                    Skip(BulkMakeupSkipReason.SameMinute);
                    continue;
                }
                rowCards.Add(new BulkMakeupCard(row.Row, employeeId, date.Value, cell.Segment, cell.Side, local.Value, utc, count ?? false, row.Remark));

                void Skip(BulkMakeupSkipReason reason) => skipped.Add(new BulkMakeupSkip(row.Row, row.Account, date.Value, cell.Column, reason));
            }

            if (rowCards.Count > 0 && row.Remark.Length < AttendanceConsts.MinCorrectionReasonLength)
                Error(date, BulkMakeupSheet.Remark, BulkMakeupErrorKind.RemarkTooShort, $"补了卡就要写备注，至少 {AttendanceConsts.MinCorrectionReasonLength} 个字");
            cards.AddRange(rowCards);
        }
        return new BulkMakeupPlan(cards, skipped, errors);
    }

    private static string Normalize(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c))).Replace('：', ':');

    private static DateTime TruncateToMinute(DateTime utc) => new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMinute, utc.Kind);
}

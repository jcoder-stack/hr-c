using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Correction.BulkMakeup;

/// <summary>HR 填回的补卡表逐格判定：哪些时间生成补卡、哪些因导出后情况变了而跳过、哪些是错误要整份退回。判错了要么补错卡，要么白白退回 HR 的文件。</summary>
public class BulkMakeupImport_Tests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
    private static readonly DateOnly Date = new(2026, 11, 4);
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();

    private static DateTime Local(DateOnly date, int h, int m) => date.ToDateTime(new TimeOnly(h, m));
    private static DateTime Local(int h, int m) => Local(Date, h, m);

    /// <summary>A：上午缺上班卡、下班已打 12:01，下午整段被假勤盖住；B：夜班 20:00—次日 08:00 整段缺。</summary>
    private static readonly Dictionary<(Guid, DateOnly), MissingCardDay> Listed = new()
    {
        [(A, Date)] = new MissingCardDay(A, Date, null, null, BulkMakeupCategory.MissingCheckIn, new[]
        {
            new MakeupCard(1, PunchType.CheckIn, MakeupCardState.Missing, Local(8, 30), null),
            new MakeupCard(1, PunchType.CheckOut, MakeupCardState.Punched, Local(12, 0), Local(12, 1)),
            new MakeupCard(2, PunchType.CheckIn, MakeupCardState.NotNeeded, Local(13, 30), null),
            new MakeupCard(2, PunchType.CheckOut, MakeupCardState.NotNeeded, Local(17, 30), null)
        }),
        [(B, Date)] = new MissingCardDay(B, Date, null, null, BulkMakeupCategory.WeComNoRecord, new[]
        {
            new MakeupCard(1, PunchType.CheckIn, MakeupCardState.Missing, Local(20, 0), null),
            new MakeupCard(1, PunchType.CheckOut, MakeupCardState.Missing, Local(Date.AddDays(1), 8, 0), null)
        })
    };

    private static BulkMakeupContext Context(bool closed = false) => new("2026-11", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), closed,
        new Dictionary<string, Guid> { ["D001"] = A, ["D002"] = B }, Listed,
        // A 当天 08:20 已有一张没配上段的卡
        new Dictionary<Guid, HashSet<DateTime>> { [A] = new() { Local(8, 20).AddHours(-8) } }, Zone);

    private static readonly string[] Header = BulkMakeupSheet.Headers(2).ToArray();

    /// <summary>A 那天照导出原样、只填了上午上班卡的一行；<paramref name="overrides"/> 按列名改格子。</summary>
    private static IReadOnlyList<object?> RowOfA(params (string Column, object? Value)[] overrides)
    {
        var cells = new Dictionary<string, object?>
        {
            [BulkMakeupSheet.Account] = "D001", [BulkMakeupSheet.Date] = "2026-11-04",
            ["第1段上班"] = "08:31", ["第1段下班"] = "已打 12:01", ["第2段上班"] = "不需要", ["第2段下班"] = "不需要",
            [BulkMakeupSheet.CountAsMakeup] = "是", [BulkMakeupSheet.Remark] = "忘打卡，班组长确认"
        };
        foreach (var (column, value) in overrides) cells[column] = value;
        return Header.Select(h => cells.GetValueOrDefault(h)).ToList();
    }

    private static BulkMakeupPlan Validate(params IReadOnlyList<object?>[] rows)
        => BulkMakeupImport.Validate(BulkMakeupSheet.Parse(new[] { (IReadOnlyList<object?>)Header.Cast<object?>().ToList() }.Concat(rows).ToList()), Context());

    [Fact]
    public void Filled_times_become_cards_with_the_rows_count_and_remark()
    {
        var b = RowOfA((BulkMakeupSheet.Account, "D002"), ("第1段上班", "19:52"), ("第1段下班", "次日 08:06"), ("第2段上班", null), ("第2段下班", null),
            (BulkMakeupSheet.CountAsMakeup, null), (BulkMakeupSheet.Remark, "企微丢失卡"));

        var plan = Validate(RowOfA(), b);

        plan.Errors.ShouldBeEmpty();
        plan.Skipped.ShouldBeEmpty();
        plan.Cards.Select(c => (c.EmployeeId, c.Side, c.Local, c.CountAsMakeup)).ShouldBe(new[]
        {
            (A, PunchType.CheckIn, Local(8, 31), true),
            (B, PunchType.CheckIn, Local(19, 52), false),
            (B, PunchType.CheckOut, Local(Date.AddDays(1), 8, 6), false)
        });
        plan.Cards[0].Reason.ShouldBe("忘打卡，班组长确认");
        plan.Cards[0].Utc.ShouldBe(Local(0, 31));
    }

    [Theory]
    [InlineData(BulkMakeupSheet.Account, "D999", BulkMakeupErrorKind.UnknownAccount)]
    [InlineData(BulkMakeupSheet.Date, "2026-12-01", BulkMakeupErrorKind.DateOutOfPeriod)]
    [InlineData(BulkMakeupSheet.Date, "11月4日", BulkMakeupErrorKind.InvalidDate)]
    [InlineData("第1段上班", "8点半", BulkMakeupErrorKind.InvalidTime)]
    [InlineData("第1段上班", "2026-11-06 08:30", BulkMakeupErrorKind.TimeOutOfDay)]
    [InlineData("第1段下班", "已打 12:30", BulkMakeupErrorKind.SystemCellChanged)]
    [InlineData(BulkMakeupSheet.Remark, "忘了", BulkMakeupErrorKind.RemarkTooShort)]
    [InlineData(BulkMakeupSheet.CountAsMakeup, "算", BulkMakeupErrorKind.InvalidCountAsMakeup)]
    public void Each_kind_of_mistake_is_an_error_on_its_cell(string column, string value, BulkMakeupErrorKind kind)
    {
        var error = Validate(RowOfA((column, value))).Errors.ShouldHaveSingleItem();
        (error.Row, error.Column, error.Kind).ShouldBe((2, column, kind));
    }

    [Fact]
    public void A_time_in_a_segment_the_shift_does_not_have_is_an_error()
    {
        var row = RowOfA((BulkMakeupSheet.Account, "D002"), ("第1段上班", null), ("第1段下班", null), ("第2段上班", "08:00"), ("第2段下班", null));
        var error = Validate(row).Errors.ShouldHaveSingleItem();
        (error.Column, error.Kind).ShouldBe(("第2段上班", BulkMakeupErrorKind.SystemCellChanged));
    }

    [Fact]
    public void The_same_person_and_day_twice_is_an_error_on_the_second_row()
    {
        var error = Validate(RowOfA(), RowOfA()).Errors.ShouldHaveSingleItem();
        (error.Row, error.Kind).ShouldBe((3, BulkMakeupErrorKind.DuplicateRow));
    }

    [Fact]
    public void A_closed_period_refuses_the_whole_file()
        => BulkMakeupImport.Validate(BulkMakeupSheet.Parse(new[] { Header.Cast<object?>().ToList(), RowOfA() }), Context(closed: true))
            .Errors.ShouldContain(e => e.Kind == BulkMakeupErrorKind.PeriodClosed && e.Row == null);

    [Theory]
    [InlineData("2026-11-05", "第1段上班", "08:31", BulkMakeupSkipReason.DayNotListed)]
    [InlineData("2026-11-04", "第1段下班", "12:05", BulkMakeupSkipReason.AlreadyPunched)]
    [InlineData("2026-11-04", "第2段上班", "13:31", BulkMakeupSkipReason.NoLongerMissing)]
    [InlineData("2026-11-04", "第1段上班", "08:20", BulkMakeupSkipReason.SameMinute)]
    public void A_card_no_longer_needed_since_export_is_skipped_without_error(string date, string column, string value, BulkMakeupSkipReason reason)
    {
        // 跳过的卡不算补了卡，备注留空也不报错
        var plan = Validate(RowOfA((BulkMakeupSheet.Date, date), ("第1段上班", null), (column, value), (BulkMakeupSheet.Remark, null)));

        plan.Errors.ShouldBeEmpty();
        plan.Cards.ShouldBeEmpty();
        var skip = plan.Skipped.ShouldHaveSingleItem();
        (skip.Column, skip.Reason).ShouldBe((column, reason));
    }

    [Theory]
    [InlineData("第1段上班", "已打 08:27")]
    [InlineData("第1段上班", "不需要")]
    [InlineData("第1段下班", null)]
    public void System_cells_whose_card_changed_since_export_add_nothing(string column, string? value)
    {
        // 导出时这一格是「已打」或「不需要」、此后卡被作废或班次变了：不是 HR 改的
        var plan = Validate(RowOfA(("第1段上班", null), (column, value), (BulkMakeupSheet.Remark, null)));
        (plan.Errors.Count, plan.Skipped.Count, plan.Cards.Count).ShouldBe((0, 0, 0));
    }

    public static IEnumerable<object?[]> Times() => new[]
    {
        new object?[] { "08:51", "2026-11-04 08:51", null },
        new object?[] { "8:05", "2026-11-04 08:05", null },
        new object?[] { "08：51", "2026-11-04 08:51", null },
        new object?[] { "次日 08:06", "2026-11-05 08:06", null },
        new object?[] { "次日08:06", "2026-11-05 08:06", null },
        new object?[] { "2026-11-04 19:52", "2026-11-04 19:52", null },
        new object?[] { "2026-11-05 08:00", "2026-11-05 08:00", null },
        new object?[] { "2026-11-06 08:00", null, BulkMakeupErrorKind.TimeOutOfDay },
        new object?[] { "2026-11-03 23:59", null, BulkMakeupErrorKind.TimeOutOfDay },
        new object?[] { "24:00", null, BulkMakeupErrorKind.InvalidTime },
        new object?[] { "08:60", null, BulkMakeupErrorKind.InvalidTime },
        // 秒舍去，不进位：17:59:40 进位成 18:00 会把早退抹掉
        new object?[] { "17:59:40", "2026-11-04 17:59", null },
        new object?[] { "次日 08:06:59", "2026-11-05 08:06", null },
        new object?[] { "2026/11/04 08:00", null, BulkMakeupErrorKind.InvalidTime },
        new object?[] { "明天 08:00", null, BulkMakeupErrorKind.InvalidTime },
        // Excel 存成时间、日期时间或序号的格子
        new object?[] { new DateTime(1899, 12, 30, 8, 51, 0), "2026-11-04 08:51", null },
        new object?[] { new DateTime(1899, 12, 30, 8, 50, 59, 600), "2026-11-04 08:51", null },
        new object?[] { new DateTime(2026, 11, 5, 8, 6, 0), "2026-11-05 08:06", null },
        new object?[] { new DateTime(2026, 11, 7, 8, 6, 0), null, BulkMakeupErrorKind.TimeOutOfDay },
        new object?[] { new TimeSpan(19, 52, 0), "2026-11-04 19:52", null },
        new object?[] { new TimeSpan(17, 59, 40), "2026-11-04 17:59", null },
        new object?[] { new DateTime(2026, 11, 4, 18, 54, 47), "2026-11-04 18:54", null },
        new object?[] { 0.5, "2026-11-04 12:00", null },
        new object?[] { new DateTime(2026, 11, 5, 8, 0, 0).ToOADate(), "2026-11-05 08:00", null }
    };

    [Theory]
    [MemberData(nameof(Times))]
    public void Times_are_read_as_this_day_next_day_or_a_full_date_time_within_them(object value, string? expected, BulkMakeupErrorKind? error)
    {
        var (local, kind) = BulkMakeupTime.Parse(value, Date);
        local?.ToString("yyyy-MM-dd HH:mm").ShouldBe(expected);
        kind.ShouldBe(error);
    }
}

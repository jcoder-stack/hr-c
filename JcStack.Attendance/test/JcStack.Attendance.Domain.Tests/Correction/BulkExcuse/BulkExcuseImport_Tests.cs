using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Correction.BulkExcuse;

/// <summary>HR 填回的豁免表逐行判定：哪些天生成豁免、哪些因导出后情况变了而跳过、哪些是错误要整份退回。判错了要么豁免错人错天，要么白白退回 HR 的文件。</summary>
public class BulkExcuseImport_Tests
{
    private static readonly DateOnly Date = new(2026, 11, 4);
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();

    private static AbsentDaySource Absent(Guid employeeId, DateOnly date)
        => new(employeeId, date, null, null, new DayFigures(0, 0, 0, 0, 0, 0, 480, 480, 0, AttendanceIssueFlags.Absent));

    /// <summary>A、B 在 11-04 旷工待豁免；A 在 11-05 已被豁免过。</summary>
    private static BulkExcuseContext Context(bool closed = false) => new("2026-11", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), closed,
        new Dictionary<string, Guid> { ["D001"] = A, ["D002"] = B },
        new AbsentDayFinding(new List<AbsentDaySource> { Absent(A, Date), Absent(B, Date) }, new HashSet<(Guid, DateOnly)> { (A, Date.AddDays(1)) }));

    /// <param name="date">为空即 2026-11-04。</param>
    private static IReadOnlyList<object?> Row(string account = "D001", object? date = null, string? confirm = "是", string? remark = "班组长确认在岗")
    {
        date ??= "2026-11-04";
        var cells = new Dictionary<string, object?>
        {
            [BulkExcuseSheet.Account] = account, [BulkExcuseSheet.Date] = date, [BulkExcuseSheet.Absent] = "8 小时",
            [BulkExcuseSheet.Confirm] = confirm, [BulkExcuseSheet.Remark] = remark
        };
        return BulkExcuseSheet.Headers.Select(h => cells.GetValueOrDefault(h)).ToList();
    }

    private static BulkExcusePlan Validate(params IReadOnlyList<object?>[] rows) => Validate(Context(), rows);

    private static BulkExcusePlan Validate(BulkExcuseContext context, params IReadOnlyList<object?>[] rows)
        => BulkExcuseImport.Validate(BulkExcuseSheet.Parse(new[] { (IReadOnlyList<object?>)BulkExcuseSheet.Headers.Cast<object?>().ToList() }.Concat(rows).ToList()), context);

    [Fact]
    public void Confirmed_rows_become_excusals_with_the_remark_and_blank_rows_are_left_alone()
    {
        // 第 4 行没确认：这天导出后已不旷工也不列进跳过
        var plan = Validate(Row(), Row("D002", date: new DateTime(2026, 11, 4), remark: "打卡机故障已报修"), Row(date: "2026-11-06", confirm: null, remark: null));

        plan.Errors.ShouldBeEmpty();
        plan.Skipped.ShouldBeEmpty();
        plan.Days.Select(d => (d.Row, d.EmployeeId, d.Date, d.Reason)).ShouldBe(new[] { (2, A, Date, "班组长确认在岗"), (3, B, Date, "打卡机故障已报修") });
    }

    [Theory]
    [InlineData("D999", "2026-11-04", "是", "班组长确认在岗", BulkExcuseSheet.Account, BulkExcuseErrorKind.UnknownAccount)]
    [InlineData("D001", "2026-12-01", "是", "班组长确认在岗", BulkExcuseSheet.Date, BulkExcuseErrorKind.DateOutOfPeriod)]
    [InlineData("D001", "11月4日", "是", "班组长确认在岗", BulkExcuseSheet.Date, BulkExcuseErrorKind.InvalidDate)]
    [InlineData("D001", "2026-11-04", "否", "班组长确认在岗", BulkExcuseSheet.Confirm, BulkExcuseErrorKind.InvalidConfirm)]
    [InlineData("D001", "2026-11-04", "是", "在岗", BulkExcuseSheet.Remark, BulkExcuseErrorKind.RemarkTooShort)]
    // 跳过的天填了「是」也要有备注：确认豁免本身就要写原因
    [InlineData("D001", "2026-11-05", "是", null, BulkExcuseSheet.Remark, BulkExcuseErrorKind.RemarkTooShort)]
    public void Each_kind_of_mistake_is_an_error_on_its_cell(string account, string date, string confirm, string? remark, string column, BulkExcuseErrorKind kind)
    {
        var plan = Validate(Row(account, date, confirm, remark));

        var error = plan.Errors.ShouldHaveSingleItem();
        (error.Row, error.Column, error.Kind).ShouldBe((2, column, kind));
        plan.Days.ShouldBeEmpty();
    }

    [Fact]
    public void The_same_person_and_day_twice_is_an_error_on_the_second_row()
    {
        var error = Validate(Row(), Row(confirm: null)).Errors.ShouldHaveSingleItem();
        (error.Row, error.Kind).ShouldBe((3, BulkExcuseErrorKind.DuplicateRow));
    }

    [Fact]
    public void A_closed_period_refuses_the_whole_file()
        => Validate(Context(closed: true), Row()).Errors.ShouldContain(e => e.Kind == BulkExcuseErrorKind.PeriodClosed && e.Row == null);

    [Theory]
    [InlineData("2026-11-05", BulkExcuseSkipReason.AlreadyConcluded)]
    [InlineData("2026-11-06", BulkExcuseSkipReason.NoLongerAbsent)]
    public void A_day_no_longer_listed_since_export_is_skipped_without_error(string date, BulkExcuseSkipReason reason)
    {
        var plan = Validate(Row(date: date));

        plan.Errors.ShouldBeEmpty();
        plan.Days.ShouldBeEmpty();
        plan.Skipped.ShouldHaveSingleItem().Reason.ShouldBe(reason);
    }
}

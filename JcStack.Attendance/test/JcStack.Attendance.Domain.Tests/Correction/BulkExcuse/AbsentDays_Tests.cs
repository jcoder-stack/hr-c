using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Correction.BulkExcuse;

/// <summary>批量豁免旷工列哪些天：列漏了 HR 要逐天去豁免，列多了会把 HR 已经下过结论的天又豁免一遍。</summary>
public class AbsentDays_Tests
{
    private static readonly DateOnly Date = new(2026, 11, 4);
    private static readonly Guid A = Guid.NewGuid();

    private static AbsentDaySource Day(int absent)
        => new(A, Date, null, null, new DayFigures(0, 0, 0, 0, 0, 0, absent, 480, 0, absent > 0 ? AttendanceIssueFlags.Absent : AttendanceIssueFlags.None));

    private static AbsentDayFinding Judge(AbsentDaySource day, IReadOnlyCollection<AttendanceCorrection>? corrections = null, IReadOnlyList<ClosedRange>? closed = null)
        => AbsentDays.Judge(new AbsentDayInput(new[] { day }, corrections ?? Array.Empty<AttendanceCorrection>(), closed ?? Array.Empty<ClosedRange>()));

    [Theory]
    [InlineData(480, true)]
    [InlineData(0, false)]
    public void Only_days_with_absent_minutes_are_listed(int absent, bool listed)
        => Judge(Day(absent)).Listed.Count.ShouldBe(listed ? 1 : 0);

    [Fact]
    public void Closed_days_are_not_listed()
        => Judge(Day(480), closed: new[] { new ClosedRange(Date, Date, "2026-11") }).Listed.ShouldBeEmpty();

    public static IEnumerable<object[]> Corrections() => new[]
    {
        new object[] { new ConfirmPayload(AttendanceIssueFlags.Absent, 0, 0, 480), false },
        new object[] { new ExcuseDayPayload(AttendanceIssueFlags.Late), false },
        new object[] { new ClerkDayPayload(8m, ClerkMarks.None, "8", "文员表"), false },
        new object[] { new KeepSystemPayload(8m, ClerkMarks.None, "8", "文员表"), false },
        new object[] { new ConfirmSchedulePayload(null), true },
        new object[] { new AddPunchPayload(Date.ToDateTime(new TimeOnly(0, 30), DateTimeKind.Utc), PunchKind.Normal), true }
    };

    [Theory]
    [MemberData(nameof(Corrections))]
    public void Days_hr_already_concluded_are_not_listed_but_remembered(CorrectionPayload payload, bool listed)
    {
        var correction = new AttendanceCorrection(Guid.NewGuid(), null, A, Date.AddDays(-1), Date, payload, "HR 已经核实过");

        var finding = Judge(Day(480), new[] { correction });

        finding.Listed.Count.ShouldBe(listed ? 1 : 0);
        finding.Concluded.Contains((A, Date)).ShouldBe(!listed);
        // 核算异常里这天仍算旷工，豁免表没列它要计进对数说明
        finding.ConcludedAbsent.Count.ShouldBe(listed ? 0 : 1);
    }

    /// <summary>今天没过完不列，但要计数：核算异常的旷工天数 = 列出 + 已下结论 + 今天（+ 没企微账号）。</summary>
    [Theory]
    [InlineData(-1, 1, 0)]
    [InlineData(0, 0, 1)]
    public void Today_is_counted_but_not_listed(int dayOffset, int listed, int today)
    {
        var finding = AbsentDays.Judge(new AbsentDayInput(new[] { Day(480) }, Array.Empty<AttendanceCorrection>(), Array.Empty<ClosedRange>(), Date.AddDays(-dayOffset)));

        (finding.Listed.Count, finding.Today.Count).ShouldBe((listed, today));
    }
}

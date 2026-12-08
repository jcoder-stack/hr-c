using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class WeComNoRecord_Tests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly Guid Group = Guid.NewGuid();
    private static readonly DateOnly Fri = new(2026, 11, 20);
    private static DateOnly D(int offset) => Fri.AddDays(offset);

    private static IssueAnalysisDay Day(Guid emp, DateOnly date, int absent = 480, int punches = 0, bool hasRequest = false,
        DayKind kind = DayKind.ScheduledWorkday, Guid? group = null)
        => new(emp, date, group ?? Group, null, kind, SettlementMode.System, absent > 0 ? AttendanceIssueFlags.Absent : AttendanceIssueFlags.None,
            0, 0, absent, punches, hasRequest);

    private static WeComNoRecordInput Input(IEnumerable<IssueAnalysisDay> days, IEnumerable<DateOnly>? reported = null,
        IEnumerable<(Guid, DateOnly)>? observed = null, IEnumerable<Guid>? present = null, IEnumerable<AttendanceCorrection>? corrections = null,
        IEnumerable<ClosedRange>? closed = null, IEnumerable<Guid>? silent = null)
    {
        var list = days.ToList();
        return new WeComNoRecordInput(list, (observed ?? []).ToHashSet(),
            (reported ?? list.Select(d => d.Date).Distinct()).ToHashSet(),
            (present ?? list.Select(d => d.EmployeeId).Distinct()).ToHashSet(),
            (corrections ?? []).ToList(), (closed ?? []).ToList(), (silent ?? []).ToHashSet());
    }

    private static AttendanceCorrection Fix(Guid emp, DateOnly date, CorrectionKind kind)
    {
        CorrectionPayload payload = kind switch
        {
            CorrectionKind.Confirm => new ConfirmPayload(AttendanceIssueFlags.Absent, 0, 0, 480),
            CorrectionKind.ExcuseDay => new ExcuseDayPayload(AttendanceIssueFlags.Absent),
            CorrectionKind.ClerkDay => new ClerkDayPayload(8, ClerkMarks.None, "x", "test"),
            CorrectionKind.KeepSystem => new KeepSystemPayload(8, ClerkMarks.None, "x", "test"),
            CorrectionKind.ConfirmSchedule => new ConfirmSchedulePayload(null),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return new AttendanceCorrection(Guid.NewGuid(), null, emp, date, date, payload, "测试用纠正原因说明");
    }

    [Theory]
    [InlineData("base", 1)]
    [InlineData("noAbsent", 0)]
    [InlineData("punched", 0)]
    [InlineData("observed", 0)]
    [InlineData("notReported", 0)]
    [InlineData("notInContacts", 0)]
    [InlineData("silent", 0)]
    [InlineData("closed", 0)]
    [InlineData("halfDayRequest", 1)]
    public void Judge_requires_every_condition(string breaks, int expected)
    {
        var day = breaks switch
        {
            "noAbsent" => Day(A, Fri, absent: 0),
            "punched" => Day(A, Fri, punches: 1),
            "halfDayRequest" => Day(A, Fri, absent: 240, hasRequest: true),
            _ => Day(A, Fri)
        };
        var input = Input([day],
            reported: breaks == "notReported" ? [] : [Fri],
            observed: breaks == "observed" ? [(A, Fri)] : null,
            present: breaks == "notInContacts" ? [] : [A],
            silent: breaks == "silent" ? [A] : null,
            closed: breaks == "closed" ? [new ClosedRange(Fri, Fri, "2026-11")] : null);

        var judged = WeComNoRecord.Judge(input);

        judged.Count.ShouldBe(expected);
        if (expected == 1) judged[0].ShouldBe(new WeComNoRecordDay(A, Fri, Group, WeComNoRecordState.Pending));
    }

    [Theory]
    [InlineData(new[] { CorrectionKind.Confirm }, WeComNoRecordState.Confirmed)]
    [InlineData(new[] { CorrectionKind.ConfirmSchedule }, WeComNoRecordState.Pending)]
    [InlineData(new[] { CorrectionKind.Confirm, CorrectionKind.ConfirmSchedule }, WeComNoRecordState.Confirmed)]
    [InlineData(new[] { CorrectionKind.ExcuseDay }, null)]
    [InlineData(new[] { CorrectionKind.ClerkDay }, null)]
    [InlineData(new[] { CorrectionKind.KeepSystem }, null)]
    public void Correction_state(CorrectionKind[] kinds, WeComNoRecordState? expected)
    {
        var input = Input([Day(A, Fri)], corrections: kinds.Select(k => Fix(A, Fri, k)));

        var judged = WeComNoRecord.Judge(input);

        if (expected is null) judged.ShouldBeEmpty();
        else judged.Single().State.ShouldBe(expected.Value);
    }

    [Fact]
    public void Days_without_any_api_report_are_not_judged()
    {
        var input = Input([Day(A, Fri)], reported: [], observed: [(B, Fri)]);

        WeComNoRecord.Judge(input).ShouldBeEmpty();
    }

    [Fact]
    public void Only_people_missing_a_report_are_judged()
    {
        var input = Input([Day(A, Fri), Day(B, Fri)], observed: [(A, Fri)]);

        WeComNoRecord.Judge(input).Select(d => d.EmployeeId).ShouldBe([B]);
    }

    [Fact]
    public void Span_ignores_rest_days()
    {
        var days = new[] { Day(A, D(0)), Day(A, D(1), absent: 0, kind: DayKind.RestDay), Day(A, D(2), absent: 0, kind: DayKind.RestDay), Day(A, D(3)) };
        var input = Input(days);

        var spans = WeComNoRecord.Spans(input, WeComNoRecord.Judge(input), WeComNoRecordState.Pending);

        spans.Single().Dates.ShouldBe([D(0), D(3)]);
    }

    [Fact]
    public void Span_skips_days_not_reported()
    {
        var days = new[] { Day(A, D(0)), Day(A, D(1)), Day(A, D(2)) };
        var input = Input(days, reported: [D(0), D(2)]);

        var spans = WeComNoRecord.Spans(input, WeComNoRecord.Judge(input), WeComNoRecordState.Pending);

        spans.Single().Dates.ShouldBe([D(0), D(2)]);
    }

    [Fact]
    public void Span_breaks_on_confirmed_and_on_present_day()
    {
        var days = new[] { Day(A, D(0)), Day(A, D(1)), Day(A, D(2)) };
        var confirmed = Input(days, corrections: [Fix(A, D(1), CorrectionKind.Confirm)]);
        var present = Input(days, observed: [(A, D(1))]);

        WeComNoRecord.Spans(confirmed, WeComNoRecord.Judge(confirmed), WeComNoRecordState.Pending).Select(s => s.Dates.Count).ShouldBe([1, 1]);
        WeComNoRecord.Spans(confirmed, WeComNoRecord.Judge(confirmed), WeComNoRecordState.Confirmed).Single().Dates.ShouldBe([D(1)]);
        WeComNoRecord.Spans(present, WeComNoRecord.Judge(present), WeComNoRecordState.Pending).Select(s => s.Dates.Count).ShouldBe([1, 1]);
    }

    [Fact]
    public void Span_breaks_on_day_handled_by_another_correction_and_on_group_change()
    {
        var days = new[] { Day(A, D(0)), Day(A, D(1)), Day(A, D(2)), Day(A, D(3), group: Guid.NewGuid()) };
        var input = Input(days, corrections: [Fix(A, D(1), CorrectionKind.ExcuseDay)]);

        var spans = WeComNoRecord.Spans(input, WeComNoRecord.Judge(input), WeComNoRecordState.Pending);

        spans.Select(s => s.Dates.Count).ShouldBe([1, 1, 1]);
    }

    [Fact]
    public void Span_is_ongoing_only_at_last_judgable_day()
    {
        var lastAbsent = Input([Day(A, D(0), absent: 0), Day(A, D(1))]);
        var normalAfter = Input([Day(A, D(0)), Day(A, D(1), absent: 0)]);
        var onlyUnjudgableAfter = Input([Day(A, D(0)), Day(A, D(1), absent: 0), Day(A, D(2), absent: 0)], reported: [D(0)]);

        WeComNoRecord.Spans(lastAbsent, WeComNoRecord.Judge(lastAbsent), WeComNoRecordState.Pending).Single().Ongoing.ShouldBeTrue();
        WeComNoRecord.Spans(normalAfter, WeComNoRecord.Judge(normalAfter), WeComNoRecordState.Pending).Single().Ongoing.ShouldBeFalse();
        WeComNoRecord.Spans(onlyUnjudgableAfter, WeComNoRecord.Judge(onlyUnjudgableAfter), WeComNoRecordState.Pending).Single().Ongoing.ShouldBeTrue();
    }

    [Fact]
    public void ReportGap_has_three_outcomes()
    {
        var days = new[] { D(0), D(1), D(2) };

        WeComNoRecord.ReportGap(days, [], lastBefore: null).ShouldBe(new WeComReportGap(null));
        WeComNoRecord.ReportGap(days, [D(0)], lastBefore: D(-9)).ShouldBe(new WeComReportGap(D(1)));
        WeComNoRecord.ReportGap(days, [D(2)], lastBefore: null).ShouldBeNull();
    }

    [Fact]
    public void ReportGap_starts_the_day_after_the_last_report_when_all_reports_are_before_the_range()
        => WeComNoRecord.ReportGap([D(2), D(1), D(3)], [], lastBefore: D(-9)).ShouldBe(new WeComReportGap(D(-8)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReportGap_needs_a_judgable_day(bool reportedBefore)
        => WeComNoRecord.ReportGap([], [], reportedBefore ? D(-9) : null).ShouldBeNull();
}

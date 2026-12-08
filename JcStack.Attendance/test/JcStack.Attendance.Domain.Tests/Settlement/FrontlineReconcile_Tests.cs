using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using JcStack.Attendance.Settlement.WeComReconcile;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Settlement;

public class FrontlineReconcile_Tests
{
    [Theory]
    [InlineData("8", 8.0, ClerkMarks.None)]
    [InlineData("6.5", 6.5, ClerkMarks.None)]
    [InlineData("⊙", null, ClerkMarks.PersonalLeave)]
    [InlineData("⊙◎", null, ClerkMarks.PersonalLeave | ClerkMarks.SeniorityLeave)]
    [InlineData("/", null, ClerkMarks.Normal)]
    // 文字里的 / 是日期，不是「正常」
    [InlineData("9/28离职", null, ClerkMarks.None)]
    public void Cells_are_read_as_hours_and_marks(string text, double? hours, ClerkMarks marks)
    {
        var cell = FrontlineCell.Parse(text);
        cell.Hours.ShouldBe(hours.HasValue ? (decimal)hours.Value : null);
        cell.Marks.ShouldBe(marks);
    }

    private static List<IReadOnlyList<object?>> Sheet(string title, string weekdayOfDay1, params object?[][] people)
    {
        var header = new object?[] { "NO.", "姓名", "日期" }.Concat(Enumerable.Range(1, 31).Select(d => (object?)d.ToString()))
            .Concat(new object?[] { "正常出勤总时长", "事假\n(小时)", "年假/（小时）" }).ToArray();
        var weekdays = new object?[] { null, null, "星期", weekdayOfDay1 };
        return new List<IReadOnlyList<object?>> { new object?[] { title }, header, weekdays }.Concat(people.Select(p => (IReadOnlyList<object?>)p)).ToList();
    }

    private static object?[] Person(string name, Dictionary<int, string> days, string personal = "", string annual = "")
    {
        var row = new object?[3 + 31 + 3];
        row[0] = "1"; row[1] = name; row[2] = "正班时长";
        foreach (var (day, text) in days) row[2 + day] = text;
        row[3 + 31 + 1] = personal; row[3 + 31 + 2] = annual;
        return row;
    }

    [Theory]
    // 表名「2026年3月」没改过，标题与星期都是 9 月
    [InlineData("2026年3月", "2026年9月考勤统计表", "二", "2026-09")]
    // 标题抄成 9 月，表名与星期是 10 月
    [InlineData("10月IQC", "2026年9月考勤统计表", "四", "2026-10")]
    // 没有星期时以标题为准
    [InlineData("Sheet1", "2026年9月考勤统计表", "", "2026-09")]
    // 星期行是旧模板没改：哪个都对不上时以标题为准并提醒
    [InlineData("2026年3月", "2026年9月考勤统计表", "一", "2026-09")]
    [InlineData("10月", "考勤统计表", "五", null)]
    public void The_month_is_the_candidate_whose_weekday_matches(string sheetName, string title, string weekday, string? expected)
    {
        var sheet = FrontlineSheetParser.Parse(sheetName, Sheet(title, weekday));
        sheet.Month?.ToString("yyyy-MM").ShouldBe(expected);
        if (expected == null) sheet.Problem.ShouldNotBeNull();
    }

    [Fact]
    public void Each_person_has_their_days_and_leave_totals()
    {
        var sheet = FrontlineSheetParser.Parse("9月", Sheet("2026年9月考勤统计表", "二",
            Person("张 三", new() { [1] = "8", [2] = "⊙" }, personal: "8"),
            Person("", new() { [1] = "8" })));

        var p = sheet.People.Single();
        p.Name.ShouldBe("张三");
        p.Days.Count.ShouldBe(30);
        p.Days[new DateOnly(2026, 9, 2)].Marks.ShouldBe(ClerkMarks.PersonalLeave);
        p.Leaves["事假"].Hours.ShouldBe(8m);
        p.Leaves["年假"].Hours.ShouldBe(0m);
        p.Leaves.ContainsKey("病假").ShouldBeFalse();
    }

    private static FrontlineOurDay Work(decimal hours, int absent = 0, params LeaveType[] leaves) => new(DayKind.ScheduledWorkday, hours, leaves, absent, false);

    public static IEnumerable<object[]> DayCases() => new[]
    {
        new object[] { "8", Work(8m), FrontlineDayIssue.None },
        new object[] { "6.5", Work(6.4m), FrontlineDayIssue.Hours },
        new object[] { "⊙", Work(0m, 0, LeaveType.Personal), FrontlineDayIssue.None },
        new object[] { "⊙", Work(0m, 480), FrontlineDayIssue.PersonalLeave },
        // 调休落在系统的休息日上算对上
        new object[] { "◆", new FrontlineOurDay(DayKind.RestDay, 0m, Array.Empty<LeaveType>(), 0, false), FrontlineDayIssue.None },
        new object[] { "▲", Work(0m), FrontlineDayIssue.Holiday },
        new object[] { "▲", new FrontlineOurDay(DayKind.CompensatoryRest, 0m, Array.Empty<LeaveType>(), 0, false), FrontlineDayIssue.None },
        new object[] { "○", Work(0m), FrontlineDayIssue.Absent },
        // 系统判了旷工，文员记了正常出勤
        new object[] { "8", Work(0m, 480), FrontlineDayIssue.Hours | FrontlineDayIssue.Absent },
        // 只写「/」没写小时数，工时没法比
        new object[] { "/", Work(7.5m), FrontlineDayIssue.None }
    };

    private static FrontlineOurDay Counted(decimal hours, decimal overtime)
        => new(DayKind.ScheduledWorkday, hours, Array.Empty<LeaveType>(), 0, false, overtime, OvertimeCounted: true);

    [Theory]
    // 统计加班的组：正班比正班，加班行比系统加班，各按一位小数取整
    [InlineData(true, "8", 2.0, 8.0, 2.0, FrontlineDayIssue.None)]
    [InlineData(true, "8", 2.0, 8.0, 1.5, FrontlineDayIssue.Overtime)]
    [InlineData(true, "8", 2.04, 8.0, 2.0, FrontlineDayIssue.None)]
    // 文员加班行空、系统算了加班
    [InlineData(true, "8", 0.0, 8.0, 1.0, FrontlineDayIssue.Overtime)]
    [InlineData(true, "7", 2.0, 8.0, 1.0, FrontlineDayIssue.Hours | FrontlineDayIssue.Overtime)]
    // 周六规则：正班空、整天记在加班行，加起来等于系统正班，正班与加班都不算差异
    [InlineData(true, "", 8.0, 8.0, 0.0, FrontlineDayIssue.None)]
    [InlineData(true, "", 8.0, 8.0, 3.0, FrontlineDayIssue.None)]
    // 工作日正班空、只记加班行但与系统正班差一点：加班行当正班比，不比加班
    [InlineData(true, "", 8.0, 7.5, 0.0, FrontlineDayIssue.Hours)]
    [InlineData(false, "", 8.0, 7.5, 0.0, FrontlineDayIssue.Hours)]
    // 没开统计加班的组：加班行不比，只认周六规则
    [InlineData(false, "8", 2.0, 8.0, 0.0, FrontlineDayIssue.None)]
    [InlineData(false, "8", 2.0, 10.0, 0.0, FrontlineDayIssue.None)]
    [InlineData(false, "8", 1.0, 10.0, 0.0, FrontlineDayIssue.Hours)]
    [InlineData(false, "", 8.0, 8.0, 0.0, FrontlineDayIssue.None)]
    public void The_overtime_row_is_compared_only_where_the_group_counts_overtime(bool counted, string text, double overtime, double ourHours, double ourOvertime, FrontlineDayIssue expected)
    {
        var ours = counted ? Counted((decimal)ourHours, (decimal)ourOvertime) : Work((decimal)ourHours);
        FrontlineComparer.Issues(FrontlineCell.Parse(text), ours, (decimal)overtime).ShouldBe(expected);
    }

    private static FrontlineOurDay Saturday(int regularMinutes, decimal work, decimal overtime, bool counted)
        => new(DayKind.ScheduledWorkday, work, Array.Empty<LeaveType>(), 0, false, overtime, counted, regularMinutes);

    // 只记加班行按正班分钟拆：夜班应出勤 10 小时、班内有 2 小时在加班起算之后，正班 8；与系统正班 8 加班 2 一致
    [Theory]
    [InlineData(480, 8.0, 2.0, FrontlineDayIssue.None)]
    [InlineData(600, 8.0, 2.0, FrontlineDayIssue.Hours | FrontlineDayIssue.Overtime)]
    public void The_overtime_row_only_split_uses_the_regular_minutes(int regularMinutes, double ourHours, double ourOvertime, FrontlineDayIssue expected)
        => FrontlineComparer.Issues(FrontlineCell.Parse(""), Saturday(regularMinutes, (decimal)ourHours, (decimal)ourOvertime, true), 10m).ShouldBe(expected);

    [Theory]
    // 排班工作日只记加班行：按应出勤拆成正班与加班
    [InlineData(480, 8.0, 8.0, 0.0, true, FrontlineDayIssue.None)]
    [InlineData(480, 8.0, 7.5, 0.0, true, FrontlineDayIssue.Hours)]
    [InlineData(480, 10.0, 8.0, 2.0, true, FrontlineDayIssue.None)]
    [InlineData(480, 10.0, 8.0, 1.5, true, FrontlineDayIssue.Overtime)]
    // 没开统计加班：只比正班
    [InlineData(480, 10.0, 8.0, 0.0, false, FrontlineDayIssue.None)]
    // 取不到应出勤：整行当正班，不比加班
    [InlineData(0, 10.0, 10.0, 0.0, true, FrontlineDayIssue.None)]
    [InlineData(0, 10.0, 8.0, 2.0, true, FrontlineDayIssue.Hours)]
    public void An_overtime_row_only_workday_is_split_at_the_scheduled_hours(int scheduled, double row, double ourHours, double ourOvertime, bool counted, FrontlineDayIssue expected)
        => FrontlineComparer.Issues(FrontlineCell.Parse(""), Saturday(scheduled, (decimal)ourHours, (decimal)ourOvertime, counted), (decimal)row).ShouldBe(expected);

    [Theory]
    [InlineData(true, 480, 8.0, 2.0)]
    [InlineData(false, 480, 8.0, null)]
    [InlineData(true, 0, 10.0, 0.0)]
    public void Taking_the_clerk_on_an_overtime_row_only_workday_records_the_split(bool counted, int scheduled, double expectedHours, double? expectedOvertime)
    {
        var clerk = FrontlineComparer.ClerkChoice(FrontlineCell.Parse(""), 10m, Saturday(scheduled, 7.5m, 0m, counted)).Effect;
        clerk!.Hours.ShouldBe((decimal)expectedHours);
        clerk.Overtime.ShouldBe(expectedOvertime.HasValue ? (decimal)expectedOvertime.Value : null);
    }

    [Fact]
    public void The_overtime_total_includes_the_part_above_scheduled_hours_of_an_overtime_row_only_workday()
    {
        var date = new DateOnly(2026, 9, 5);
        var clerk = new FrontlinePerson("张三", new Dictionary<DateOnly, FrontlineCell> { [date] = FrontlineCell.Parse("") },
            new Dictionary<string, (string, decimal?)>(), new Dictionary<DateOnly, decimal> { [date] = 10m });
        var days = new Dictionary<DateOnly, FrontlineOurDay> { [date] = Saturday(480, 8m, 2m, true) };

        var total = FrontlineComparer.CompareTotals(clerk, days, 8 * 60, 2 * 60, Array.Empty<LeaveTypeMinutes>()).Single(t => t.Key == FrontlineComparer.OvertimeKey);

        total.Theirs.ShouldBe(2m);
        total.Agree.ShouldBeTrue();
    }

    // 忽略加班：只因加班对不上的天不列，同时还有别的原因的天只剩别的原因；周六规则与拆分照旧
    [Theory]
    [InlineData("8", 2.0, 8.0, 1.5, FrontlineDayIssue.None)]
    [InlineData("8", 0.0, 8.0, 1.0, FrontlineDayIssue.None)]
    [InlineData("7", 2.0, 8.0, 1.0, FrontlineDayIssue.Hours)]
    [InlineData("", 8.0, 8.0, 0.0, FrontlineDayIssue.None)]
    [InlineData("", 8.0, 7.5, 0.0, FrontlineDayIssue.Hours)]
    public void Ignoring_overtime_drops_only_the_overtime_reason(string text, double overtime, double ourHours, double ourOvertime, FrontlineDayIssue expected)
        => FrontlineComparer.Issues(FrontlineCell.Parse(text), Counted((decimal)ourHours, (decimal)ourOvertime), (decimal)overtime, WithoutOvertime).ShouldBe(expected);

    [Fact]
    public void An_ignored_overtime_total_is_shown_but_never_disagrees()
    {
        var date = new DateOnly(2026, 9, 5);
        var clerk = new FrontlinePerson("张三", new Dictionary<DateOnly, FrontlineCell> { [date] = FrontlineCell.Parse("8") },
            new Dictionary<string, (string, decimal?)>(), new Dictionary<DateOnly, decimal> { [date] = 3m });
        var days = new Dictionary<DateOnly, FrontlineOurDay> { [date] = Counted(8m, 1m) };

        var normal = FrontlineComparer.CompareTotals(clerk, days, 8 * 60, 60, Array.Empty<LeaveTypeMinutes>()).Single(t => t.Key == FrontlineComparer.OvertimeKey);
        var ignored = FrontlineComparer.CompareTotals(clerk, days, 8 * 60, 60, Array.Empty<LeaveTypeMinutes>(), WithoutOvertime).Single(t => t.Key == FrontlineComparer.OvertimeKey);

        normal.Agree.ShouldBeFalse();
        (ignored.Theirs, ignored.Ours, ignored.Agree).ShouldBe((3m, 1m, true));
    }

    private const FrontlineCompareItems WithoutOvertime = FrontlineCompareItems.All & ~FrontlineCompareItems.Overtime;
    private const FrontlineCompareItems DurationOnly = FrontlineCompareItems.All & ~FrontlineCompareItems.LeaveType;
    private const FrontlineCompareItems TypeOnly = FrontlineCompareItems.All & ~FrontlineCompareItems.LeaveDuration;

    private static FrontlineOurDay OnLeave(int leaveMinutes, DayKind kind = DayKind.ScheduledWorkday, decimal hours = 0m)
        => new(kind, hours, leaveMinutes > 0 ? new[] { LeaveType.Sick } : Array.Empty<LeaveType>(), 0, false, RegularMinutes: kind == DayKind.ScheduledWorkday ? 480 : 0, LeaveMinutes: leaveMinutes);

    // 忽略假别只比请假时长：文员请假 = 正班时长 − 文员小时，系统请假 = 各类请假之和；文员请了假而系统没有也算对不上；调休落在休息日照旧对上
    [Theory]
    [InlineData("⊙", 480, DayKind.ScheduledWorkday, 0.0, true, FrontlineDayIssue.None)]
    [InlineData("⊙", 480, DayKind.ScheduledWorkday, 0.0, false, FrontlineDayIssue.PersonalLeave)]
    [InlineData("4.4⊙", 222, DayKind.ScheduledWorkday, 4.4, true, FrontlineDayIssue.LeaveDuration)]
    [InlineData("4.4⊙", 216, DayKind.ScheduledWorkday, 4.4, true, FrontlineDayIssue.None)]
    // 系统工作日有假、文员没写请假符号就是文员没记假，在岗小时正好扣掉了假的也算（休息日按自然日计的假不算）；写了公假的按折出的时长比
    [InlineData("8", 240, DayKind.ScheduledWorkday, 8.0, true, FrontlineDayIssue.ClerkLeaveMissing)]
    [InlineData("4", 240, DayKind.ScheduledWorkday, 4.0, true, FrontlineDayIssue.ClerkLeaveMissing)]
    [InlineData("◇", 480, DayKind.ScheduledWorkday, 0.0, true, FrontlineDayIssue.None)]
    [InlineData("◎", 0, DayKind.ScheduledWorkday, 0.0, true, FrontlineDayIssue.LeaveDuration)]
    [InlineData("◆", 0, DayKind.RestDay, 0.0, true, FrontlineDayIssue.None)]
    [InlineData("", 480, DayKind.RestDay, 0.0, true, FrontlineDayIssue.None)]
    [InlineData("", 480, DayKind.ScheduledWorkday, 0.0, true, FrontlineDayIssue.ClerkLeaveMissing)]
    [InlineData("8", 480, DayKind.ScheduledWorkday, 0.0, false, FrontlineDayIssue.Hours)]
    public void Ignoring_leave_type_compares_only_leave_duration(string text, int ourLeave, DayKind kind, double ourHours, bool ignore, FrontlineDayIssue expected)
        => FrontlineComparer.Issues(FrontlineCell.Parse(text), OnLeave(ourLeave, kind, (decimal)ourHours), items: ignore ? DurationOnly : TypeOnly).ShouldBe(expected);

    // 假别合计列全空时按逐日符号折：只写 ⊙ 的工作日算整天（正班时长），写了在岗小时的扣掉；合计列有数就用合计列
    [Theory]
    [InlineData("", "", 16)]
    [InlineData("8", "8", 8)]
    public void Leave_total_falls_back_to_the_day_marks_when_the_leave_columns_are_blank(string text, string personal, decimal theirs)
    {
        var day1 = new DateOnly(2026, 10, 5); var day2 = new DateOnly(2026, 10, 6);
        var clerk = new FrontlinePerson("张三", new Dictionary<DateOnly, FrontlineCell> { [day1] = FrontlineCell.Parse("⊙"), [day2] = FrontlineCell.Parse("⊙") },
            new Dictionary<string, (string, decimal?)> { ["事假"] = (text, personal == "" ? 0m : decimal.Parse(personal)), ["病假"] = ("", 0m) });
        var days = new Dictionary<DateOnly, FrontlineOurDay> { [day1] = OnLeave(0), [day2] = OnLeave(0) };

        FrontlineComparer.CompareTotals(clerk, days, 0, 0, Array.Empty<LeaveTypeMinutes>()).Single(t => t.Key == FrontlineComparer.LeaveTotalKey).Theirs.ShouldBe(theirs);
    }

    [Fact]
    public void Leave_total_is_always_listed_and_compared_only_when_ignoring_leave_type()
    {
        var date = new DateOnly(2026, 9, 2);
        var clerk = new FrontlinePerson("张三", new Dictionary<DateOnly, FrontlineCell> { [date] = FrontlineCell.Parse("⊙") },
            new Dictionary<string, (string, decimal?)> { ["事假"] = ("8", 8m), ["病假"] = ("", 0m) });
        var days = new Dictionary<DateOnly, FrontlineOurDay> { [date] = OnLeave(480) };
        var leaves = new[] { new LeaveTypeMinutes(LeaveType.Sick, 480, 1m) };

        var normal = FrontlineComparer.CompareTotals(clerk, days, 0, 0, leaves, TypeOnly);
        var ignored = FrontlineComparer.CompareTotals(clerk, days, 0, 0, leaves, DurationOnly);

        var shown = normal.Single(t => t.Key == FrontlineComparer.LeaveTotalKey);
        (shown.Theirs, shown.Ours, shown.Ignored).ShouldBe((8m, 8m, true));
        normal.Where(t => t.Key is "事假" or "病假").ShouldAllBe(t => !t.Agree);
        var total = ignored.Single(t => t.Key == FrontlineComparer.LeaveTotalKey);
        (total.Theirs, total.Ours, total.Ignored, total.Agree).ShouldBe((8m, 8m, false, true));
        ignored.Where(t => t.Key is "事假" or "病假").ShouldAllBe(t => t.Ignored && t.Agree);
    }

    [Theory]
    // 统计加班的天：正班取正班行、加班取加班行
    [InlineData(true, true, "8", 2.0, 8.0, 2.0)]
    [InlineData(true, true, "8", 0.0, 8.0, 0.0)]
    // 休息日正班空只记加班的，正班按 0
    [InlineData(true, false, "", 8.0, 0.0, 8.0)]
    // 工作日正班空只记加班行：加班行当正班，加班 0
    [InlineData(true, true, "", 8.0, 8.0, 0.0)]
    [InlineData(false, true, "", 8.0, 8.0, null)]
    // 没开统计加班：只记正班，休息日正班空的不能以文员为准
    [InlineData(false, true, "8", 2.0, 8.0, null)]
    [InlineData(false, false, "", 8.0, null, null)]
    public void Taking_the_clerk_records_the_overtime_row_only_on_counted_days(bool counted, bool workday, string text, double overtime, double? expectedHours, double? expectedOvertime)
    {
        var cell = FrontlineCell.Parse(text);
        var day = new FrontlineOurDay(workday ? DayKind.ScheduledWorkday : DayKind.RestDay, 7.5m, Array.Empty<LeaveType>(), 0, false, 0m, counted);
        var clerk = FrontlineComparer.ClerkChoice(cell, (decimal)overtime, day).Effect;
        if (expectedHours.HasValue) clerk!.Hours.ShouldBe((decimal)expectedHours.Value);
        clerk?.Overtime.ShouldBe(expectedOvertime.HasValue ? (decimal)expectedOvertime.Value : null);
        (clerk != null).ShouldBe(expectedHours.HasValue);
    }

    [Theory]
    [MemberData(nameof(DayCases))]
    public void Day_issues_follow_the_clerk_marks(string text, FrontlineOurDay ours, FrontlineDayIssue expected)
        => FrontlineComparer.Issues(FrontlineCell.Parse(text), ours, items: TypeOnly).ShouldBe(expected);

    [Theory]
    [InlineData("7.5", true)]
    [InlineData("⊙", true)]
    [InlineData("◆", true)]
    [InlineData("○", true)]
    [InlineData("⊙∪", true)]
    // 司龄假、公假没有对应假别；法定节假日要改日历；正常、空格没给数字
    [InlineData("◎", false)]
    [InlineData("◇", false)]
    [InlineData("▲", false)]
    [InlineData("/", false)]
    [InlineData("", false)]
    public void Only_cells_with_a_system_meaning_can_be_taken_as_is(string text, bool applicable)
    {
        var cell = FrontlineCell.Parse(text);
        (new ClerkDayOverride(cell.Hours, cell.Marks, 0m, Guid.NewGuid()).Resolve(workday: true, overtimeCounted: false, regularMinutes: 0, systemHours: 0m) != null).ShouldBe(applicable);
    }

    [Fact]
    public void Taking_the_clerk_hours_clears_penalties_and_keeps_the_raw_result()
    {
        var input = For(FX2()).Punches("08:30", "15:00").Build();
        var result = AttendanceCalculator.Calculate(input with { ClerkOverride = new ClerkDayOverride(9.5m, ClerkMarks.None, 0m, Guid.NewGuid()) });

        result.Figures.TotalWorkMinutes.ShouldBe(570);
        result.Figures.LateMinutes.ShouldBe(0);
        result.Figures.EarlyLeaveMinutes.ShouldBe(0);
        result.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        result.Segments.ShouldAllBe(s => s.LateMinutes == 0 && s.EarlyLeaveMinutes == 0);
        result.RawFigures!.LateMinutes.ShouldBe(30);
    }

    [Theory]
    // 只写旷工 ○：打了整天卡也整天记旷工，不记工时
    [InlineData(ClerkMarks.Absent, null, true)]
    // 只写调休 ◆：整天记调休假
    [InlineData(ClerkMarks.CompensatoryLeave, LeaveType.CompensatoryTime, false)]
    public void Taking_an_absence_or_compensatory_mark_replaces_the_whole_day(ClerkMarks marks, LeaveType? leave, bool absent)
    {
        var input = For(FX2()).Punches("08:00", "17:30").Build();
        var result = AttendanceCalculator.Calculate(input with { ClerkOverride = new ClerkDayOverride(null, marks, 0m, Guid.NewGuid()) });
        var scheduled = result.Figures.ScheduledMinutes;

        result.Figures.TotalWorkMinutes.ShouldBe(0);
        result.Figures.AbsentMinutes.ShouldBe(absent ? scheduled : 0);
        result.Figures.IssueFlags.ShouldBe(absent ? AttendanceIssueFlags.Absent : AttendanceIssueFlags.None);
        result.Figures.LeaveMinutes.ShouldBe(leave == null ? 0 : scheduled);
        result.AppliedRequests.Select(a => a.LeaveType).ShouldBe(leave == null ? Array.Empty<LeaveType?>() : new LeaveType?[] { leave });
        result.RawFigures!.TotalWorkMinutes.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Taking_a_clerk_leave_mark_records_a_full_day_of_that_leave()
    {
        var correctionId = Guid.NewGuid();
        var input = For(FX2()).Build();
        var result = AttendanceCalculator.Calculate(input with { ClerkOverride = new ClerkDayOverride(null, ClerkMarks.PersonalLeave, 0m, correctionId) });

        result.Figures.AbsentMinutes.ShouldBe(0);
        result.Figures.LeaveMinutes.ShouldBe(result.Figures.ScheduledMinutes);
        result.AppliedRequests.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            a => a.LeaveType.ShouldBe(LeaveType.Personal), a => a.RequestId.ShouldBe(correctionId));
    }
}

public class ReconcileSnapshot_Tests
{
    [Fact]
    public void Saved_clerk_sheets_read_back_into_the_same_comparison_input()
    {
        var sheet = new FrontlineSheet("9月", "2026年9月考勤统计表", new DateOnly(2026, 9, 1), null, new[]
        {
            new FrontlinePerson("张三",
                new Dictionary<DateOnly, FrontlineCell> { [new(2026, 9, 1)] = FrontlineCell.Parse("8"), [new(2026, 9, 2)] = FrontlineCell.Parse("⊙◎"), [new(2026, 9, 3)] = FrontlineCell.Parse("9/28离职") },
                new Dictionary<string, (string, decimal?)> { ["事假"] = ("8", 8m), ["年假"] = ("#REF!", null) },
                new Dictionary<DateOnly, decimal> { [new(2026, 9, 5)] = 8m })
        }, Note: "星期行不对");

        var back = FrontlineSnapshot.Deserialize(FrontlineSnapshot.Serialize(new[] { new FrontlineUpload("仓储.xlsx", sheet) })).Single();

        back.FileName.ShouldBe("仓储.xlsx");
        back.Sheet.Month.ShouldBe(sheet.Month);
        back.Sheet.Note.ShouldBe("星期行不对");
        var p = back.Sheet.People.Single();
        p.Days.ShouldBe(sheet.People[0].Days);
        p.Leaves["年假"].Hours.ShouldBeNull();
        p.OvertimeOn(new DateOnly(2026, 9, 5)).ShouldBe(8m);
    }

    [Fact]
    public void Saved_wecom_report_reads_back_with_unreadable_and_blank_cells_intact()
    {
        var report = new WeComMonthlyReport(
            new[] { WeComReportColumns.Find("应出勤天数")!, WeComReportColumns.Find("事假")! }, new[] { "加班时长(小时)" }, new[] { "奇怪列" },
            new[] { new WeComReportPerson("a1", "某人", "部门", new Dictionary<string, WeComReportCell> { ["应出勤天数"] = WeComReportCell.Parse("abc"), ["事假"] = WeComReportCell.Parse("--") }) });

        var back = WeComReportSnapshot.Deserialize(WeComReportSnapshot.Serialize(report));

        back.Columns.Select(c => c.Key).ShouldBe(new[] { "应出勤天数", "事假" });
        back.UnknownColumns.ShouldBe(new[] { "奇怪列" });
        back.People.Single().Cells.ShouldBe(report.People[0].Cells);
    }
}

public class FrontlineTotals_Tests
{
    [Theory]
    // 正班 8 + 8，周六正班空加班 8；系统三天各 8，共 24。统计加班时加一行加班总时长：周六那天不计，文员 2 + 2 对系统 210 分钟
    [InlineData(true, 4.0, 3.5)]
    [InlineData(false, null, null)]
    public void The_overtime_total_appears_only_when_the_group_counts_overtime(bool counted, double? theirs, double? ours)
    {
        DateOnly D(int d) => new(2026, 9, d);
        var clerk = new FrontlinePerson("张三",
            new Dictionary<DateOnly, FrontlineCell> { [D(1)] = FrontlineCell.Parse("8"), [D(2)] = FrontlineCell.Parse("8"), [D(5)] = FrontlineCell.Parse("") },
            new Dictionary<string, (string, decimal?)>(),
            new Dictionary<DateOnly, decimal> { [D(1)] = 2m, [D(2)] = 2m, [D(5)] = 8m });
        var work = new FrontlineOurDay(Schedule.DayKind.ScheduledWorkday, 8m, Array.Empty<Request.LeaveType>(), 0, false, 1.5m, counted);
        var days = new Dictionary<DateOnly, FrontlineOurDay> { [D(1)] = work, [D(2)] = work, [D(5)] = work };

        var totals = FrontlineComparer.CompareTotals(clerk, days, 24 * 60, 210, Array.Empty<LeaveTypeMinutes>());

        totals.Single(t => t.Key == FrontlineComparer.WorkHoursKey).Theirs.ShouldBe(24m);
        var overtime = totals.SingleOrDefault(t => t.Key == FrontlineComparer.OvertimeKey);
        overtime?.Theirs.ShouldBe((decimal?)theirs);
        overtime?.Ours.ShouldBe((decimal)ours!.Value);
        (overtime != null).ShouldBe(counted);
    }
}

public class ClerkDayEffects_Tests
{
    [Fact]
    public async System.Threading.Tasks.Task A_saved_choice_carries_the_clerk_cell_as_recorded()
    {
        var date = new DateOnly(2026, 9, 1);
        var employee = Guid.NewGuid();
        var choice = new Correction.AttendanceCorrection(Guid.NewGuid(), null, employee, date, date,
            new Correction.ClerkDayPayload(8m, ClerkMarks.None, "8", "仓储·9月", 2m), "一线人员对账：以文员表为准");

        var effects = await new Correction.CorrectionEffectResolver(NSubstitute.Substitute.For<Punch.IPunchRecordRepository>())
            .ResolveAsync(employee, new[] { choice });

        effects.ClerkDayFor(date).ShouldBe(new ClerkDayOverride(8m, ClerkMarks.None, 2m, choice.Id));
    }
}

public class FrontlineDecisionStaleness_Tests
{
    // 以文员为准、以系统为准都按正班行、符号、加班行认：文员之后改了任何一项，选择就对不上了
    [Theory]
    [InlineData(8.0, ClerkMarks.None, 2.0, true)]
    [InlineData(8.0, ClerkMarks.None, 3.0, false)]
    [InlineData(7.0, ClerkMarks.None, 2.0, false)]
    [InlineData(8.0, ClerkMarks.Late, 2.0, false)]
    public void A_decision_goes_stale_when_any_part_of_the_clerk_cell_changes(double hours, ClerkMarks marks, double overtime, bool matches)
    {
        new Correction.ClerkDayPayload(8m, ClerkMarks.None, "8", "仓储·9月", 2m).Matches((decimal)hours, marks, (decimal)overtime).ShouldBe(matches);
        new Correction.KeepSystemPayload(8m, ClerkMarks.None, "8", "仓储·9月", 2m).Matches((decimal)hours, marks, (decimal)overtime).ShouldBe(matches);
    }

    // 没采用加班的选择：加班行改了不失效；正班行空时加班行是正班的来源，改了仍失效
    [Theory]
    [InlineData(8.0, 3.0, true)]
    [InlineData(7.0, 2.0, false)]
    public void A_choice_that_did_not_adopt_overtime_ignores_overtime_row_changes(double hours, double overtime, bool matches)
        => new Correction.ClerkDayPayload(8m, ClerkMarks.None, "8", "仓储·9月", 2m, AdoptOvertime: false).Matches((decimal)hours, ClerkMarks.None, (decimal)overtime).ShouldBe(matches);

    [Fact]
    public void A_choice_whose_regular_came_from_the_overtime_row_still_goes_stale_with_it()
        => new Correction.ClerkDayPayload(null, ClerkMarks.None, "", "仓储·9月", 8m, AdoptOvertime: false, OvertimeFedRegular: true).Matches(null, ClerkMarks.None, 6m).ShouldBeFalse();

    // 加班行是否参与正班：正班行空的拆分、正班加加班行等于系统工时的整体采用算参与，其余不算
    [Theory]
    [InlineData(null, 10.0, true, 480, 8.0, true)]
    [InlineData(6.0, 2.0, false, 480, 8.0, true)]
    [InlineData(8.0, 2.0, true, 480, 8.0, false)]
    [InlineData(6.0, 2.0, false, 480, 7.0, false)]
    public void The_overtime_row_feeds_the_regular_by_the_same_reading_as_the_comparison(double? hours, double overtime, bool workday, int scheduled, double systemHours, bool expected)
        => ClerkDayOverride.OvertimeFeedsRegular((decimal?)hours, (decimal)overtime, workday, scheduled, (decimal)systemHours).ShouldBe(expected);

    // 假别照系统的司龄假只能按系统假别记：系统请假还在仍是已选，请假撤了回到待处理；事假没有系统请假时照文员假别记，不失效
    [Theory]
    [InlineData("◎", ClerkMarks.SeniorityLeave, true, true)]
    [InlineData("◎", ClerkMarks.SeniorityLeave, false, false)]
    [InlineData("⊙", ClerkMarks.PersonalLeave, false, true)]
    public void A_kept_type_choice_goes_stale_when_the_system_leave_it_relies_on_disappears(string text, ClerkMarks marks, bool systemHasLeave, bool matches)
        => new Correction.ClerkDayPayload(null, marks, text, "仓储·9月", KeepSystemLeaveType: true).Matches(null, marks, 0m, systemHasLeave).ShouldBe(matches);
}

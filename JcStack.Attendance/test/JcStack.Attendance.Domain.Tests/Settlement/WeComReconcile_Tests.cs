using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement.WeComReconcile;
using Shouldly;
using Volo.Abp;
using Xunit;
using static JcStack.Attendance.Settlement.SummaryScenario;

namespace JcStack.Attendance.Settlement;

public class WeComReconcile_Tests
{
    private static readonly string?[] Upper = { "姓名", "账号", "所属规则", "基础信息", null, null, "考勤概况", null, null, "异常统计", null, null, "假勤统计", null, "加班统计", null };
    private static readonly string?[] Lower = { null, null, null, "部门", "职务", "工号", "应出勤天数(天)", "实际出勤天数(天)", "休息天数(天)", "迟到次数(次)", "迟到时长(分钟)", "补卡次数(次)", "事假(小时)", "病假(天)", "加班时长(小时)", "1\n星期二" };

    private static WeComMonthlyReport Report(params string?[][] people)
        => WeComMonthlyReportParser.Parse(new List<IReadOnlyList<string?>> { new string?[] { "上下班打卡_月报" }, new string?[] { "统计时间:09-01 ～ 09-30" }, Upper, Lower }
            .Concat(people).ToList());

    private static string?[] Row(string account, string scheduled = "22", string actual = "22", string late = "0", string lateMin = "0", string makeup = "0", string personal = "--", string sick = "--")
        => new[] { "某人", account, "规则", "部门A", "职员", "", scheduled, actual, "8", late, lateMin, makeup, personal, sick, "0", "正常" };

    private static WeComReconcileOurSide Ours(SettlementMode mode = SettlementMode.System, decimal actual = 22m, int scheduled = 22, int lateMinutes = 0, int lateDays = 0,
        int makeups = 0, params LeaveTypeMinutes[] leaves)
        => new(mode, SummaryFigures.Empty with { ScheduledDays = scheduled, ActualWorkDays = actual, LateMinutes = lateMinutes, MakeupCount = makeups }, leaves, lateDays, 0);

    private static Dictionary<string, WeComReconcileCell> Compare(WeComMonthlyReport report, WeComReconcileOurSide ours)
        => WeComReportComparer.Compare(report.People[0], ours, report.Columns, report.PrecisionOf).ToDictionary(c => c.Column.Key);

    [Fact]
    public void Two_row_header_is_merged_and_columns_are_sorted_into_compared_skipped_and_unknown()
    {
        var report = WeComMonthlyReportParser.Parse(new List<IReadOnlyList<string?>>
        {
            Upper, Lower.Append("奇怪的列").ToArray(), Row("a1").Append("x").ToArray()
        });

        report.Columns.Select(c => c.Key).ShouldBe(new[] { "应出勤天数", "实际出勤天数", "迟到次数", "迟到时长", "补卡次数", "事假", "病假" });
        report.NotComparedColumns.Count.ShouldBe(3);
        report.UnknownColumns.ShouldBe(new[] { "奇怪的列" });
        report.People.Single().Department.ShouldBe("部门A");
    }

    [Theory]
    [InlineData("no-account")]
    [InlineData("no-people")]
    [InlineData("duplicate")]
    public void Unreadable_reports_are_rejected(string kind)
    {
        var rows = kind switch
        {
            "no-account" => new List<IReadOnlyList<string?>> { new string?[] { "姓名", "部门", "应出勤天数" }, new string?[] { "某人", "A", "22" } },
            "no-people" => new List<IReadOnlyList<string?>> { Upper, Lower, new string?[] { "某人", "" } },
            _ => new List<IReadOnlyList<string?>> { Upper, Lower, Row("a1"), Row("A1") }
        };
        Should.Throw<BusinessException>(() => WeComMonthlyReportParser.Parse(rows)).Code.ShouldBe(AttendanceErrorCodes.WeComReportInvalid);
    }

    [Theory]
    // 实际出勤企微显示一位小数：我们 21.48 取整为 21.5 与企微 21.5 一致；21.44 取整为 21.4 不一致
    [InlineData("21.5", 21.48, WeComReconcileCellStatus.Agree)]
    [InlineData("21.5", 21.44, WeComReconcileCellStatus.Differ)]
    // 企微格子是整数，但这一列固定显示一位小数：半天差异不能被取整抹掉
    [InlineData("22", 21.5, WeComReconcileCellStatus.Differ)]
    // 空格按 0，与我们的原值精确比
    [InlineData("--", 0.04, WeComReconcileCellStatus.Differ)]
    [InlineData("abc", 22, WeComReconcileCellStatus.Unreadable)]
    public void Actual_days_compare_at_display_precision(string theirs, decimal ours, WeComReconcileCellStatus expected)
        => Compare(Report(Row("a1", actual: theirs)), Ours(actual: ours))["实际出勤天数"].Status.ShouldBe(expected);

    [Fact]
    public void Late_count_is_compared_with_late_days_not_segments()
    {
        var cells = Compare(Report(Row("a1", late: "2", lateMin: "35")), Ours(lateMinutes: 35, lateDays: 2));
        cells["迟到次数"].Status.ShouldBe(WeComReconcileCellStatus.Agree);
        cells["迟到时长"].Status.ShouldBe(WeComReconcileCellStatus.Agree);
    }

    [Fact]
    public void Late_days_count_a_multi_segment_day_once_and_skip_pending_mismatch_days()
    {
        var early = Result(new Seg(400, Early: 20));
        var pendingEarly = early with { Figures = early.Figures with { IssueFlags = early.Figures.IssueFlags | Calculation.AttendanceIssueFlags.ShiftMismatch } };
        var input = new SummaryScenario()
            .Workday(new DateOnly(2026, 9, 1), WithSegments(new Seg(200, Late: 10), new Seg(200, Late: 5)))
            .Workday(new DateOnly(2026, 9, 2), Normal())
            .Workday(new DateOnly(2026, 9, 3), pendingEarly)
            .Build();

        PeriodSummarizer.LateEarlyDays(input.Schedules, input.Days.Select(d => d)).ShouldBe((1, 0));
    }

    [Theory]
    // 小时假：企微 4 小时对我们 240 分钟
    [InlineData("事假", "4", 240, 0.5, WeComReconcileCellStatus.Agree)]
    // 天假：天数相同即一致，另给按我们每天平均时长折出的小时
    [InlineData("病假", "1.0", 480, 1.0, WeComReconcileCellStatus.Agree)]
    [InlineData("病假", "2", 480, 1.0, WeComReconcileCellStatus.Differ)]
    public void Leave_columns_compare_in_their_own_unit(string column, string theirs, int ourMinutes, decimal ourDays, WeComReconcileCellStatus expected)
    {
        var type = column == "事假" ? LeaveType.Personal : LeaveType.Sick;
        var row = column == "事假" ? Row("a1", personal: theirs) : Row("a1", sick: theirs);
        var cell = Compare(Report(row), Ours(leaves: new LeaveTypeMinutes(type, ourMinutes, ourDays)))[column];

        cell.Status.ShouldBe(expected);
        if (column == "病假" && expected == WeComReconcileCellStatus.Differ)
        {
            cell.TheirHours.ShouldBe(16m);
            cell.OurHours.ShouldBe(8m);
        }
    }

    [Fact]
    public void Day_leave_we_do_not_have_cannot_be_converted_to_hours()
    {
        var cell = Compare(Report(Row("a1", sick: "1")), Ours())["病假"];
        cell.Status.ShouldBe(WeComReconcileCellStatus.Differ);
        cell.TheirHours.ShouldBeNull();
    }

    [Theory]
    [InlineData(SettlementMode.Manual, "应出勤天数", WeComReconcileCellStatus.NotComparedSettlement)]
    [InlineData(SettlementMode.Manual, "事假", WeComReconcileCellStatus.NotComparedSettlement)]
    // 全勤推定不看打卡：打卡类列不比，应出勤与假勤照比
    [InlineData(SettlementMode.PresumedPresent, "迟到次数", WeComReconcileCellStatus.NotComparedSettlement)]
    [InlineData(SettlementMode.PresumedPresent, "应出勤天数", WeComReconcileCellStatus.Differ)]
    public void Settlement_mode_decides_which_columns_are_compared(SettlementMode mode, string column, WeComReconcileCellStatus expected)
        => Compare(Report(Row("a1", scheduled: "21", late: "3")), Ours(mode))[column].Status.ShouldBe(expected);
}

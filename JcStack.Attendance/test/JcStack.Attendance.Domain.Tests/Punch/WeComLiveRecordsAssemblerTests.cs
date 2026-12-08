using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Sync;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Punch;

public class WeComLiveRecordsAssemblerTests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.CreateCustomTimeZone("utc8", TimeSpan.FromHours(8), "utc8", "utc8");
    private static readonly WeComLivePerson Person = new("测试甲", "u001", "测试部", "专员", "E001");
    private static readonly IReadOnlyDictionary<DateOnly, string> NoRequests = new Dictionary<DateOnly, string>();

    private static DateTime Utc(string local) => DateTime.SpecifyKind(DateTime.Parse(local).AddHours(-8), DateTimeKind.Utc);

    private static WeComDayReport Report(
        string date,
        int dayType = 0,
        int? earliest = 8 * 3600 + 55 * 60,
        int? latest = 18 * 3600,
        int checkins = 2,
        int regular = 8 * 3600,
        WeComDayReportException[]? exceptions = null,
        WeComShiftSegment[]? segments = null,
        WeComDayReportSpItem[]? spItems = null,
        int overtime = 0,
        string scheduleName = "测试班次")
        => new(Utc(date), "测试规则", scheduleName, dayType,
            segments ?? new[] { new WeComShiftSegment(9 * 3600, 18 * 3600) },
            checkins, regular, 8 * 3600, earliest, latest,
            exceptions ?? Array.Empty<WeComDayReportException>(), overtime,
            spItems ?? Array.Empty<WeComDayReportSpItem>());

    private static WeComPunchDetail Punch(string at, string? scheduled = null, string exception = "", string title = "", string detail = "", string wifi = "", string device = "", string type = "上班打卡", string notes = "")
        => new("测试规则", type, exception, Utc(at), scheduled == null ? null : Utc(scheduled), title, detail, wifi, device, notes);

    [Fact]
    public void Punch_Record_Shows_The_Note_After_The_Time()
    {
        var punches = new[]
        {
            Punch("2026-10-08 08:55", "2026-10-08 09:00"),
            Punch("2026-10-08 18:30", "2026-10-08 18:30", type: "下班打卡", notes: "考勤调整异常校准"),
        };
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08") }, punches, NoRequests, Tz);

        Cell(summary, 0, "打卡时间记录").ShouldBe("08:55 18:30(考勤调整异常校准)");
    }

    [Fact]
    public void Night_Shift_Out_Punch_On_The_First_Day_Belongs_To_The_Day_Before_The_Range()
    {
        var night = Report("2026-09-30", segments: new[] { new WeComShiftSegment(20 * 3600, 32 * 3600) });
        var punches = new[] { Punch("2026-10-01 08:00", "2026-10-01 08:00", type: "下班打卡") };

        var (summary, detail) = WeComLiveRecordsAssembler.Build(Person, new[] { night, Report("2026-10-01") }, punches, NoRequests, Tz,
            (new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)));

        summary.Rows.Select(r => r.Date).ShouldBe(new[] { new DateOnly(2026, 10, 1) });
        Cell(summary, 0, "打卡时间记录").ShouldBe("--");
        detail.Rows.ShouldBeEmpty();
    }

    private static string? Cell(WeComRawTable t, int row, string name, string? group = null)
    {
        var i = t.Columns.ToList().FindIndex(c => c.Name == name && (group == null || c.Group == group));
        i.ShouldBeGreaterThanOrEqualTo(0, $"缺列 {name}");
        return t.Rows[row].Cells[i]?.Value;
    }

    private static WeComCellTone? Tone(WeComRawTable t, int row, string name)
    {
        var i = t.Columns.ToList().FindIndex(c => c.Name == name);
        return t.Rows[row].Cells[i]?.Tone;
    }

    [Fact]
    public void Ordinary_day_fills_identity_hours_and_exception_minutes()
    {
        var report = Report("2026-10-08", exceptions: new[]
        {
            new WeComDayReportException(1, 1, 600),
            new WeComDayReportException(3, 2, 0),
        });
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Cell(summary, 0, "时间").ShouldBe("2026/10/08 星期四");
        Cell(summary, 0, "账号").ShouldBe("u001");
        Cell(summary, 0, "所属规则").ShouldBe("测试规则");
        Cell(summary, 0, "班次").ShouldBe("09:00-18:00");
        Cell(summary, 0, "最早").ShouldBe("08:55");
        Cell(summary, 0, "最晚").ShouldBe("18:00");
        Cell(summary, 0, "标准工作时长(小时)").ShouldBe("8");
        Cell(summary, 0, "异常合计(次)").ShouldBe("3");
        Cell(summary, 0, "迟到次数(次)").ShouldBe("1");
        Cell(summary, 0, "迟到时长(分钟)").ShouldBe("10");
        Cell(summary, 0, "缺卡次数(次)").ShouldBe("2");
        Cell(summary, 0, "考勤结果").ShouldBe("迟到10分钟 缺卡2次");
        Tone(summary, 0, "考勤结果").ShouldBe(WeComCellTone.Danger);
        Tone(summary, 0, "迟到次数(次)").ShouldBe(WeComCellTone.Danger);
        Tone(summary, 0, "旷工次数(次)").ShouldBeNull();
    }

    [Fact]
    public void Zero_values_are_dashes_and_clean_day_is_normal()
    {
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08") }, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Cell(summary, 0, "迟到次数(次)").ShouldBe("--");
        Cell(summary, 0, "异常合计(次)").ShouldBe("--");
        Cell(summary, 0, "加班时长(小时)").ShouldBe("--");
        Cell(summary, 0, "考勤结果").ShouldBe("正常");
        Tone(summary, 0, "考勤结果").ShouldBeNull();
    }

    [Theory]
    [InlineData(0, "未打卡")]
    [InlineData(1, "--")]
    public void Day_without_punches_shows_missing_on_workdays_and_dashes_on_rest_days(int dayType, string expected)
    {
        var report = Report("2026-10-08", dayType, earliest: null, latest: null, checkins: 0);
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Cell(summary, 0, "最早").ShouldBe(expected);
        Cell(summary, 0, "最晚").ShouldBe(expected);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, WeComCellTone.Muted)]
    public void Rest_day_marks_the_schedule_cell_muted(int dayType, WeComCellTone? expected)
    {
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-04", dayType, earliest: null, latest: null, checkins: 0) }, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Tone(summary, 0, "班次").ShouldBe(expected);
    }

    [Fact]
    public void Schedule_text_joins_segments_and_marks_next_day_and_rest()
    {
        var multi = new[] { new WeComShiftSegment(9 * 3600, 12 * 3600), new WeComShiftSegment(13 * 3600 + 1800, 18 * 3600 + 1800) };
        var night = new[] { new WeComShiftSegment(20 * 3600, 86400 + 2 * 3600), new WeComShiftSegment(86400 + 4 * 3600, 86400 + 6 * 3600) };
        var reports = new[]
        {
            Report("2026-10-08", segments: multi), Report("2026-10-09", segments: night), Report("2026-10-10", dayType: 1, earliest: null, latest: null, checkins: 0, segments: multi),
        };
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, reports, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Cell(summary, 0, "班次").ShouldBe("09:00-12:00、13:30-18:30");
        Cell(summary, 1, "班次").ShouldBe("20:00-次日02:00、次日04:00-次日06:00");
        Cell(summary, 2, "班次").ShouldBe("休息");
    }

    [Fact]
    public void Report_date_is_the_local_calendar_day_of_the_local_midnight_instant()
    {
        var shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
        var midnight = new DateTime(2026, 10, 29, 16, 0, 0, DateTimeKind.Utc);
        var report = Report("2026-10-30") with { Date = midnight };
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, Array.Empty<WeComPunchDetail>(), NoRequests, shanghai);

        summary.Rows[0].Date.ShouldBe(new DateOnly(2026, 10, 30));
        Cell(summary, 0, "时间").ShouldBe("2026/10/30 星期五");
    }

    [Fact]
    public void Request_text_is_matched_to_the_local_day_not_the_previous_one()
    {
        var requests = new Dictionary<DateOnly, string> { [new DateOnly(2026, 10, 8)] = "事假8.0小时（10/8 08:00 - 10/8 17:30）" };
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08") }, Array.Empty<WeComPunchDetail>(), requests, Tz);

        Cell(summary, 0, "假勤申请").ShouldBe("事假8.0小时（10/8 08:00 - 10/8 17:30）");
    }

    [Fact]
    public void Missing_employee_number_is_a_dash()
    {
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person with { EmployeeNo = null }, new[] { Report("2026-10-08") }, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Cell(summary, 0, "工号").ShouldBe("--");
    }

    [Fact]
    public void Exception_minutes_round_half_away_from_zero()
    {
        var report = Report("2026-10-08", exceptions: new[] { new WeComDayReportException(1, 1, 150), new WeComDayReportException(2, 1, 90) });
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Cell(summary, 0, "迟到时长(分钟)").ShouldBe("3");
        Cell(summary, 0, "早退时长(分钟)").ShouldBe("2");
    }

    [Fact]
    public void Latest_beyond_midnight_shows_next_day_prefix()
    {
        var report = Report("2026-10-08", latest: 86400 + 7 * 3600 + 5 * 60);
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Cell(summary, 0, "最晚").ShouldBe("次日07:05");
    }

    [Fact]
    public void Leave_columns_follow_the_interface_names_and_units_in_first_seen_order()
    {
        var reports = new[]
        {
            Report("2026-10-08", spItems: new[]
            {
                new WeComDayReportSpItem(1, "事假", 1, 4 * 3600, true),
                new WeComDayReportSpItem(1, "病假", 1, 86400, false),
                new WeComDayReportSpItem(4, "外出", 1, 1800, true),
            }),
            Report("2026-10-09", spItems: new[]
            {
                new WeComDayReportSpItem(2, "补卡次数", 2, 0, false),
                new WeComDayReportSpItem(100, "外勤次数", 3, 0, false),
                new WeComDayReportSpItem(1, "事假", 1, 3600, true),
            }),
        };
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, reports, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        var cols = summary.Columns.Where(c => c.Group == "假勤统计").Select(c => c.Name).ToList();
        cols.ShouldBe(new[] { "事假(小时)", "病假(天)", "外出(小时)", "补卡次数(次)", "外勤次数(次)" });
        Cell(summary, 0, "事假(小时)").ShouldBe("4");
        Cell(summary, 0, "病假(天)").ShouldBe("1");
        Cell(summary, 0, "外出(小时)").ShouldBe("0.5");
        Cell(summary, 0, "补卡次数(次)").ShouldBe("--");
        Cell(summary, 1, "补卡次数(次)").ShouldBe("2");
        Cell(summary, 1, "外勤次数(次)").ShouldBe("3");
        Cell(summary, 1, "事假(小时)").ShouldBe("1");
    }

    [Fact]
    public void Summary_has_no_row_for_a_day_without_report_and_carries_request_text()
    {
        var reports = new[] { Report("2026-10-08"), Report("2026-10-10") };
        var requests = new Dictionary<DateOnly, string> { [new DateOnly(2026, 10, 10)] = "事假 4小时" };
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, reports, Array.Empty<WeComPunchDetail>(), requests, Tz);

        summary.Rows.Select(r => r.Date).ShouldBe(new[] { new DateOnly(2026, 10, 8), new DateOnly(2026, 10, 10) });
        Cell(summary, 1, "假勤申请").ShouldBe("事假 4小时");
    }

    [Theory]
    [InlineData("大厦A", "一层大堂", "", "", "大厦A | 一层大堂", "--")]
    [InlineData("大厦A", "", "", "", "大厦A", "--")]
    [InlineData("", "一层大堂", "", "", "一层大堂", "--")]
    [InlineData("", "", "WIFI-X", "", "--", "WIFI-X")]
    [InlineData("", "", "WIFI-X", "dev-1", "--", "dev-1")]
    public void Detail_location_and_device_follow_available_fields(string title, string detail, string wifi, string device, string location, string expectedDevice)
    {
        var punches = new[] { Punch("2026-10-08 08:55", "2026-10-08 09:00", title: title, detail: detail, wifi: wifi, device: device) };
        var (_, table) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08") }, punches, NoRequests, Tz);

        Cell(table, 0, "打卡地点").ShouldBe(location);
        Cell(table, 0, "打卡设备").ShouldBe(expectedDevice);
        Cell(table, 0, "应打卡时间").ShouldBe("09:00");
        Cell(table, 0, "实际打卡时间").ShouldBe("08:55");
        Cell(table, 0, "备注图片").ShouldBeNullOrEmpty();
    }

    [Theory]
    [InlineData("上班打卡", "", "2026-10-08 09:00", "正常", false)]
    [InlineData("外出打卡", "", "2026-10-08 10:00", "正常", false)]
    [InlineData("上班打卡", "时间异常", "2026-10-08 09:10", "迟到10分钟", true)]
    [InlineData("上班打卡", "时间异常", "2026-10-08 09:10:01", "迟到11分钟", true)]
    [InlineData("下班打卡", "时间异常", "2026-10-08 17:40", "早退20分钟", true)]
    [InlineData("上班打卡", "地点异常", "2026-10-08 09:00", "地点异常", true)]
    [InlineData("上班打卡", "设备异常", "2026-10-08 09:00", "设备异常", true)]
    public void Detail_status_converts_time_exception_to_minutes_and_keeps_other_exceptions(
        string type, string exception, string actual, string status, bool danger)
    {
        var scheduled = type == "下班打卡" ? "2026-10-08 18:00" : "2026-10-08 09:00";
        var punches = new[] { Punch(actual, scheduled, exception: exception, type: type) };
        var (_, table) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08") }, punches, NoRequests, Tz);

        Cell(table, 0, "打卡状态").ShouldBe(status);
        Tone(table, 0, "打卡状态").ShouldBe(danger ? WeComCellTone.Danger : null);
    }

    [Theory]
    [InlineData("上班打卡", "上班")]
    [InlineData("下班打卡", "下班")]
    [InlineData("外出打卡", "外出打卡")]
    public void Detail_punch_type_drops_the_card_suffix(string type, string expected)
    {
        var punches = new[] { Punch("2026-10-08 08:55", "2026-10-08 09:00", type: type) };
        var (_, table) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08") }, punches, NoRequests, Tz);

        Cell(table, 0, "打卡类型").ShouldBe(expected);
    }

    [Fact]
    public void Unpunched_row_carries_the_scheduled_time_only_in_the_status_and_stays_out_of_the_clock_list()
    {
        var punches = new[]
        {
            Punch("2026-10-08 08:55", "2026-10-08 09:00"),
            Punch("2026-10-08 18:00", "2026-10-08 18:00", exception: "未打卡", type: "下班打卡"),
        };
        var (summary, table) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08") }, punches, NoRequests, Tz);

        Cell(table, 1, "实际打卡时间").ShouldBe("--");
        Cell(table, 1, "打卡状态").ShouldBe("缺卡（18:00）");
        Tone(table, 1, "打卡状态").ShouldBe(WeComCellTone.Danger);
        Cell(summary, 0, "打卡时间记录").ShouldBe("08:55");
    }

    [Fact]
    public void Clock_list_is_sorted_space_separated_with_next_day_marks_and_dashes_when_empty()
    {
        var night = new[] { new WeComShiftSegment(19 * 3600, 86400 + 2 * 3600), new WeComShiftSegment(86400 + 3 * 3600, 86400 + 8 * 3600) };
        var reports = new[] { Report("2026-10-08", segments: night), Report("2026-10-09") };
        var punches = new[]
        {
            Punch("2026-10-09 08:18", "2026-10-09 08:00", type: "下班打卡"),
            Punch("2026-10-08 19:43", "2026-10-08 19:00"),
            Punch("2026-10-09 02:05", "2026-10-09 02:00", type: "下班打卡"),
            Punch("2026-10-09 03:53", "2026-10-09 03:00"),
        };
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, reports, punches, NoRequests, Tz);

        Cell(summary, 0, "打卡时间记录").ShouldBe("19:43 次日02:05 次日03:53 次日08:18");
        Cell(summary, 1, "打卡时间记录").ShouldBe("--");
    }

    [Fact]
    public void Detail_blank_remark_and_scheduled_time_are_dashes_but_remark_image_stays_blank()
    {
        var punches = new[] { Punch("2026-10-08 08:55", type: "外出打卡") };
        var (_, table) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08") }, punches, NoRequests, Tz);

        Cell(table, 0, "备注内容").ShouldBe("--");
        Cell(table, 0, "应打卡时间").ShouldBe("--");
        Cell(table, 0, "备注图片").ShouldBeNullOrEmpty();
    }

    [Fact]
    public void Night_shift_checkout_after_midnight_belongs_to_the_previous_day()
    {
        var night = new[] { new WeComShiftSegment(21 * 3600, 86400 + 6 * 3600) };
        var reports = new[] { Report("2026-10-08", segments: night), Report("2026-10-09") };
        var punches = new[]
        {
            Punch("2026-10-08 20:58", "2026-10-08 21:00"),
            Punch("2026-10-09 06:03", "2026-10-09 06:00", type: "下班打卡"),
            Punch("2026-10-09 08:55", "2026-10-09 09:00"),
        };
        var (_, table) = WeComLiveRecordsAssembler.Build(Person, reports, punches, NoRequests, Tz);

        table.Rows.Select(r => r.Date).ShouldBe(new[]
        {
            new DateOnly(2026, 10, 8), new DateOnly(2026, 10, 8), new DateOnly(2026, 10, 9),
        });
        Cell(table, 1, "日期").ShouldBe("2026/10/08 星期四");
        Cell(table, 1, "实际打卡时间").ShouldBe("次日06:03");
        Cell(table, 1, "应打卡时间").ShouldBe("次日06:00");
        Cell(table, 2, "实际打卡时间").ShouldBe("08:55");
    }

    private static WeComDayReportException Ex(int code, int count, int seconds) => new(code, count, seconds);

    private static WeComDayReportSpItem Sp(int type, string name, int count = 1, int seconds = 3600) => new(type, name, count, seconds, true);

    public static TheoryData<int, int, WeComDayReportException[], WeComDayReportSpItem[], string, string?> RestDayShiftCases => new()
    {
        { 1, 0, Array.Empty<WeComDayReportException>(), Array.Empty<WeComDayReportSpItem>(), "休息", "muted" },
        { 1, 2, Array.Empty<WeComDayReportException>(), Array.Empty<WeComDayReportSpItem>(), "--", null },
        { 1, 0, new[] { Ex(3, 1, 0) }, Array.Empty<WeComDayReportSpItem>(), "--", null },
        { 1, 0, Array.Empty<WeComDayReportException>(), new[] { Sp(1, "事假") }, "--", null },
        { 2, 0, Array.Empty<WeComDayReportException>(), Array.Empty<WeComDayReportSpItem>(), "休息", "muted" },
    };

    [Theory]
    [MemberData(nameof(RestDayShiftCases))]
    public void Rest_day_shift_is_rest_only_when_nothing_happened(
        int dayType, int checkins, WeComDayReportException[] exceptions, WeComDayReportSpItem[] items, string expected, string? tone)
    {
        var report = Report("2026-10-04", dayType, earliest: checkins == 0 ? null : 9 * 3600, latest: checkins == 0 ? null : 18 * 3600,
            checkins: checkins, exceptions: exceptions, spItems: items);
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Cell(summary, 0, "班次").ShouldBe(expected);
        Tone(summary, 0, "班次").ShouldBe(tone == null ? null : WeComCellTone.Muted);
    }

    public static TheoryData<int, int, WeComDayReportException[], WeComDayReportSpItem[], string, bool> ResultCases => new()
    {
        { 0, 2, new[] { Ex(1, 1, 540), Ex(3, 1, 0) }, Array.Empty<WeComDayReportSpItem>(), "迟到9分钟 缺卡1次", true },
        { 0, 2, new[] { Ex(3, 2, 0), Ex(2, 1, 1200), Ex(1, 1, 600), Ex(4, 1, 14400) }, Array.Empty<WeComDayReportSpItem>(), "旷工240分钟 迟到10分钟 早退20分钟 缺卡2次", true },
        { 1, 0, Array.Empty<WeComDayReportException>(), Array.Empty<WeComDayReportSpItem>(), "正常（休息）", false },
        { 1, 2, Array.Empty<WeComDayReportException>(), Array.Empty<WeComDayReportSpItem>(), "正常", false },
        { 0, 2, Array.Empty<WeComDayReportException>(), new[] { Sp(1, "事假", 1, 3600) }, "正常（请假）", false },
        { 0, 2, Array.Empty<WeComDayReportException>(), new[] { Sp(1, "年假", 0, 86400) }, "正常（请假）", false },
        { 0, 2, Array.Empty<WeComDayReportException>(), new[] { Sp(3, "出差", 1, 86400) }, "正常（出差）", false },
        { 0, 2, Array.Empty<WeComDayReportException>(), new[] { Sp(4, "外出", 1, 1800) }, "正常（外出）", false },
        { 0, 2, Array.Empty<WeComDayReportException>(), new[] { Sp(2, "补卡次数", 1, 0) }, "正常（补卡）", false },
        { 0, 2, Array.Empty<WeComDayReportException>(), new[] { Sp(100, "外勤次数", 1, 0) }, "正常", false },
        { 0, 2, Array.Empty<WeComDayReportException>(), new[] { Sp(1, "事假", 0, 0) }, "正常", false },
        { 0, 2, Array.Empty<WeComDayReportException>(), new[] { Sp(4, "外出", 1, 1800), Sp(1, "事假", 1, 3600) }, "正常（请假）", false },
    };

    [Theory]
    [MemberData(nameof(ResultCases))]
    public void Attendance_result_is_written_the_way_the_export_does(
        int dayType, int checkins, WeComDayReportException[] exceptions, WeComDayReportSpItem[] items, string expected, bool danger)
    {
        var report = Report("2026-10-04", dayType, earliest: checkins == 0 ? null : 9 * 3600, latest: checkins == 0 ? null : 18 * 3600,
            checkins: checkins, exceptions: exceptions, spItems: items);
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Cell(summary, 0, "考勤结果").ShouldBe(expected);
        Tone(summary, 0, "考勤结果").ShouldBe(danger ? WeComCellTone.Danger : null);
    }

    [Theory]
    [InlineData(28800, 25200, "8", "7")]
    [InlineData(27600, 27600, "7.7", "7.7")]
    [InlineData(27360, 26940, "7.6", "7.5")]
    public void Work_hours_keep_one_decimal(int standard, int actual, string expectedStandard, string expectedActual)
    {
        var report = Report("2026-10-08", regular: actual) with { StandardWorkSec = standard };
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Cell(summary, 0, "标准工作时长(小时)").ShouldBe(expectedStandard);
        Cell(summary, 0, "实际工作时长(小时)").ShouldBe(expectedActual);
    }

    [Fact]
    public void Day_without_request_shows_dashes_in_both_tables()
    {
        var punches = new[] { Punch("2026-10-08 08:55", "2026-10-08 09:00") };
        var (summary, table) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08") }, punches, NoRequests, Tz);

        Cell(summary, 0, "假勤申请").ShouldBe("--");
        Cell(table, 0, "假勤申请").ShouldBe("--");
    }

    [Theory]
    [InlineData("事假、年假8.0小时（10/8 08:00 - 10/8 17:30）", "年假", "年假8.0小时（10/8 08:00 - 10/8 17:30）")]
    [InlineData("事假、年假8.0小时（10/8 08:00 - 10/8 17:30）", "事假", "事假8.0小时（10/8 08:00 - 10/8 17:30）")]
    [InlineData("病假、丧假、产假、陪产假、工伤假1.0天（10/8 上午 - 10/8 下午）", "陪产假", "陪产假1.0天（10/8 上午 - 10/8 下午）")]
    [InlineData("事假、年假2.0小时（10/8 09:00 - 10/8 11:00）、外出1.0小时（10/8 14:00 - 10/8 15:00）", "事假", "事假2.0小时（10/8 09:00 - 10/8 11:00）、外出1.0小时（10/8 14:00 - 10/8 15:00）")]
    [InlineData("事假、年假8.0小时（10/8 08:00 - 10/8 17:30）", "调休", "事假、年假8.0小时（10/8 08:00 - 10/8 17:30）")]
    [InlineData("事假8.0小时（10/8 08:00 - 10/8 17:30）", "年假", "事假8.0小时（10/8 08:00 - 10/8 17:30）")]
    public void Merged_leave_names_are_replaced_by_the_leave_the_day_actually_has(string text, string actual, string expected)
    {
        var requests = new Dictionary<DateOnly, string> { [new DateOnly(2026, 10, 8)] = text };
        var report = Report("2026-10-08", spItems: new[] { Sp(1, actual, 0, 3600), Sp(1, "病假", 0, 0) });
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, Array.Empty<WeComPunchDetail>(), requests, Tz);

        Cell(summary, 0, "假勤申请").ShouldBe(expected);
    }

    [Fact]
    public void Merged_leave_name_stays_when_the_day_has_two_matching_leaves()
    {
        const string text = "事假、年假8.0小时（10/8 08:00 - 10/8 17:30）";
        var requests = new Dictionary<DateOnly, string> { [new DateOnly(2026, 10, 8)] = text };
        var report = Report("2026-10-08", spItems: new[] { Sp(1, "事假"), Sp(1, "年假") });
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, Array.Empty<WeComPunchDetail>(), requests, Tz);

        Cell(summary, 0, "假勤申请").ShouldBe(text);
    }

    [Fact]
    public void Detail_rule_name_follows_the_day_report_over_the_punch()
    {
        var punch = Punch("2026-10-08 08:55", "2026-10-08 09:00") with { GroupName = "打卡自带规则" };
        var (_, table) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08") }, new[] { punch }, NoRequests, Tz);

        Cell(table, 0, "所属规则").ShouldBe("测试规则");
    }

    [Fact]
    public void Detail_rule_name_falls_back_to_the_punch_when_the_day_has_no_report()
    {
        var punch = Punch("2026-10-09 08:55", "2026-10-09 09:00") with { GroupName = "打卡自带规则" };
        var (_, table) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08") }, new[] { punch }, NoRequests, Tz);

        Cell(table, 0, "所属规则").ShouldBe("打卡自带规则");
    }

    [Theory]
    [InlineData("上班打卡", "2026-10-08 09:10", "2026-10-08 09:00", 1, 540, "迟到9分钟")]
    [InlineData("上班打卡", "2026-10-08 09:10", null, 1, 540, "迟到9分钟")]
    [InlineData("下班打卡", "2026-10-08 17:40", null, 2, 1200, "早退20分钟")]
    [InlineData("上班打卡", "2026-10-08 09:10", "2026-10-08 09:00", 2, 600, "迟到10分钟")]
    [InlineData("上班打卡", "2026-10-08 09:10", null, 2, 600, "时间异常")]
    public void Detail_time_exception_prefers_the_day_report_minutes_when_that_kind_happened_once(
        string type, string actual, string? scheduled, int reportCode, int seconds, string expected)
    {
        var onDuty = type == "上班打卡";
        var kindCode = onDuty ? 1 : 2;
        var count = reportCode == kindCode ? 1 : 2;
        var exceptions = reportCode == kindCode
            ? new[] { Ex(kindCode, 1, seconds) }
            : new[] { Ex(kindCode, count, seconds) };
        var punches = new[] { Punch(actual, scheduled, exception: "时间异常", type: type) };
        var (_, table) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08", exceptions: exceptions) }, punches, NoRequests, Tz);

        Cell(table, 0, "打卡状态").ShouldBe(expected);
    }

    [Theory]
    [InlineData(0, "休息")]
    [InlineData(2, "--")]
    public void Workday_type_without_a_shift_reads_as_rest_until_someone_punches(int checkins, string expected)
    {
        var report = Report("2026-10-11", checkins: checkins, segments: Array.Empty<WeComShiftSegment>());
        var (summary, _) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, Array.Empty<WeComPunchDetail>(), NoRequests, Tz);

        Cell(summary, 0, "班次").ShouldBe(expected);
    }

    [Theory]
    [InlineData(4, "缺卡（18:00）")]
    [InlineData(3, "缺卡（18:00）")]
    public void Unpunched_row_stays_missing_when_a_leave_day_still_has_an_exception(int exceptionCode, string expected)
    {
        var report = Report("2026-10-08", spItems: new[] { Sp(1, "事假", 1, 3600) }, exceptions: new[] { new WeComDayReportException(exceptionCode, 1, 3600) });
        var punches = new[] { Punch("2026-10-08 18:00", "2026-10-08 18:00", exception: "未打卡", type: "下班打卡") };
        var (_, table) = WeComLiveRecordsAssembler.Build(Person, new[] { report }, punches, NoRequests, Tz);

        Cell(table, 0, "打卡状态").ShouldBe(expected);
        Tone(table, 0, "打卡状态").ShouldBe(WeComCellTone.Danger);
    }

    [Theory]
    [InlineData(1, "无需打卡（请假）")]
    [InlineData(3, "缺卡（18:00）")]
    [InlineData(4, "缺卡（18:00）")]
    [InlineData(0, "缺卡（18:00）")]
    public void Unpunched_row_says_no_punch_needed_only_on_a_leave_day(int spType, string expected)
    {
        var items = spType == 0 ? Array.Empty<WeComDayReportSpItem>() : new[] { Sp(spType, "某假勤", 1, 3600) };
        var punches = new[] { Punch("2026-10-08 18:00", "2026-10-08 18:00", exception: "未打卡", type: "下班打卡") };
        var (_, table) = WeComLiveRecordsAssembler.Build(Person, new[] { Report("2026-10-08", spItems: items) }, punches, NoRequests, Tz);

        Cell(table, 0, "打卡状态").ShouldBe(expected);
        Tone(table, 0, "打卡状态").ShouldBe(spType == 1 ? null : WeComCellTone.Danger);
    }
}

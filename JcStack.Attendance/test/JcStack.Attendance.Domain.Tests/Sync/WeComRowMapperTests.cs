using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Import;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComRowMapperTests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.CreateCustomTimeZone("utc8", TimeSpan.FromHours(8), "utc8", "utc8");
    private static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string> { ["u001"] = "测试甲" };

    private static DateTime Utc(string local) => DateTime.SpecifyKind(DateTime.Parse(local).AddHours(-8), DateTimeKind.Utc);

    private static WeComPunch Punch(string type, string exception, string at, string? sch = null)
        => new("u001", 1, "G", type, exception, Utc(at), sch == null ? null : Utc(sch));

    [Theory]
    [InlineData("上班打卡", "上班")]
    [InlineData("下班打卡", "下班")]
    [InlineData("外出打卡", "外出打卡")]
    public void Punch_type_text_follows_the_excel_vocabulary(string checkinType, string expected)
    {
        var result = WeComRowMapper.MapPunches(new[] { Punch(checkinType, "", "2026-10-01 08:55") }, Array.Empty<WeComDayRule>(), Names, Tz);
        result.Rows.Single().PunchTypeText.ShouldBe(expected);
    }

    [Theory]
    [InlineData("", "正常", true)]
    [InlineData("迟到", "迟到", true)]
    [InlineData("未打卡", "未打卡", false)]
    public void Missed_punches_carry_no_time_and_status_defaults_to_normal(string exception, string status, bool hasTime)
    {
        var row = WeComRowMapper.MapPunches(new[] { Punch("上班打卡", exception, "2026-10-01 09:10") }, Array.Empty<WeComDayRule>(), Names, Tz).Rows.Single();
        row.Status.ShouldBe(status);
        row.HasPunch.ShouldBe(hasTime);
        row.FromApi.ShouldBeTrue();
        row.Name.ShouldBe("测试甲");
        row.NextDay.ShouldBeFalse();
    }

    [Theory]
    [InlineData("未打卡", false)]   // 未打卡占位行：时刻填的是排班时刻
    [InlineData("", true)]         // 审批通过的补卡、管理员补的卡：时刻正好等于排班时刻，但是真实的卡
    public void Only_the_unpunched_mark_makes_a_placeholder_even_at_the_scheduled_time(string exception, bool hasPunch)
    {
        var row = WeComRowMapper.MapPunches(new[] { Punch("下班打卡", exception, "2026-10-01 18:00", sch: "2026-10-01 18:00") }, Array.Empty<WeComDayRule>(), Names, Tz).Rows.Single();
        row.HasPunch.ShouldBe(hasPunch);
    }

    [Theory]
    [InlineData("2026-10-01 23:58", "2026-10-01", 23, 58)]
    [InlineData("2026-10-02 00:02", "2026-10-02", 0, 2)]
    public void Punch_date_and_time_are_tenant_local(string local, string date, int h, int m)
    {
        var row = WeComRowMapper.MapPunches(new[] { Punch("上班打卡", "", local) }, Array.Empty<WeComDayRule>(), new Dictionary<string, string>(), Tz).Rows.Single();
        row.Date.ShouldBe(DateOnly.Parse(date));
        row.Time.ShouldBe(new TimeSpan(h, m, 0));
        row.Name.ShouldBe("");
    }

    [Fact]
    public void Times_are_truncated_to_the_minute_like_the_excel_side()
    {
        var punch = WeComRowMapper.MapPunches(new[] { new WeComPunch("u001", 1, "G", "上班打卡", "", Utc("2026-10-01 08:00").AddSeconds(37), null) },
            Array.Empty<WeComDayRule>(), Names, Tz).Rows.Single();
        punch.Time.ShouldBe(new TimeSpan(8, 0, 0));

        var makeup = Map(2, Approval(fix: new WeComPunchCorrection("下班", Utc("2026-10-02 18:30").AddSeconds(45)))).Makeups.Rows.Single();
        makeup.PunchLocal.ShouldBe(DateTime.Parse("2026-10-02 18:30"));

        var leave = Map(1, Approval(vac: new WeComVacation("事假", new WeComDateRange("hour", Utc("2026-10-02 09:00").AddSeconds(20),
            Utc("2026-10-02 11:00").AddSeconds(59), 7200)))).Leaves.Rows.Single();
        leave.StartLocal.ShouldBe(DateTime.Parse("2026-10-02 09:00"));
        leave.EndLocal.ShouldBe(DateTime.Parse("2026-10-02 11:00"));

        var outing = Map(4, Approval(att: new WeComAttendanceControl(4, new WeComDateRange("hour", Utc("2026-10-02 09:00").AddSeconds(5),
            Utc("2026-10-02 10:00").AddSeconds(5), 3600)))).Outings.Rows.Single();
        outing.StartLocal.Second.ShouldBe(0);
        outing.EndLocal.Second.ShouldBe(0);

        var head = Map(4, Approval(att: new WeComAttendanceControl(4, Range("hour", "2026-10-02 09:00", "2026-10-02 10:00", 3600)))).Outings.Rows.Single().Head;
        head.SubmittedLocal.ShouldBe(DateTime.Parse("2026-10-01 09:00"));
    }

    [Fact]
    public void Day_rule_snapshot_lands_on_the_local_date()
    {
        var rule = new WeComDayRule("u001", Utc("2026-10-01 00:00"), "G", new[] { new WeComShiftSegment(28800, 61200) });
        var snap = WeComRowMapper.MapPunches(Array.Empty<WeComPunch>(), new[] { rule }, Names, Tz).Snapshots.Single();
        snap.Date.ShouldBe(new DateOnly(2026, 10, 1));
        snap.Account.ShouldBe("u001");
        snap.RuleName.ShouldBe("G");
        snap.ShiftText.ShouldBe("08:00-17:00");
    }

    [Fact]
    public void Shift_text_covers_two_segments_overnight_and_rest()
    {
        WeComRowMapper.ShiftText(new[] { new WeComShiftSegment(28800, 43200), new WeComShiftSegment(48600, 63000) }).ShouldBe("08:00-12:00、13:30-17:30");
        WeComRowMapper.ShiftText(new[] { new WeComShiftSegment(75600, 93600) }).ShouldBe("21:00-次日02:00");
        WeComRowMapper.ShiftText(Array.Empty<WeComShiftSegment>()).ShouldBe("休息");
    }

    private static WeComApproval Approval(int status = 2, WeComVacation? vac = null, WeComAttendanceControl? att = null, WeComPunchCorrection? fix = null)
        => new("SP1", status, "u001", Utc("2026-10-01 09:00"), Utc("2026-10-01 10:30"), vac, att, fix);

    private static WeComDateRange Range(string type, string begin, string end, long sec) => new(type, Utc(begin), Utc(end), sec);

    private static WeComApprovalRows Map(int recordType, WeComApproval a) => WeComRowMapper.MapApprovals(new[] { (recordType, a) }, Names, Tz, ApprovalFieldMap.Empty);

    [Fact]
    public void Configured_controls_fill_reason_and_type_specific_fields_on_every_request_kind()
    {
        var fields = ApprovalFieldMap.Normalize(["r1"], ["cat"], ["r2"], ["loc"], ["r3"], ["dest"], ["r4"]);
        var extras = new WeComApprovalExtras(
            [new("r1", "Textarea", null, "请假事由"), new("cat", "Selector", null, "年假"), new("r2", "Textarea", null, "外出事由"),
                new("loc", "Text", null, "客户处"), new("r3", "Selector", null, "出差事由"), new("dest", "Text", null, "上海"),
                new("r4", "Textarea", null, "补卡事由")],
            [new("u001", 2, "同意", Utc("2026-10-01 10:30"))], [], [new("u002", Utc("2026-10-01 11:00:05"), "收到", 0)]);
        WeComApproval With(WeComVacation? vac = null, WeComAttendanceControl? att = null, WeComPunchCorrection? fix = null)
            => Approval(vac: vac, att: att, fix: fix) with { Extras = extras };
        WeComApprovalRows MapWith(int type, WeComApproval a) => WeComRowMapper.MapApprovals(new[] { (type, a) }, Names, Tz, fields);

        var leave = MapWith(1, With(vac: new WeComVacation("事假", new WeComDateRange("hour", Utc("2026-10-02 09:00"), Utc("2026-10-02 11:00"), 7200)))).Leaves.Rows.Single();
        leave.Head.Reason.ShouldBe("请假事由");
        leave.Category.ShouldBe("年假");
        leave.Head.ApprovalComment.ShouldBe("已同意|测试甲同意 已同意  10/1 10:30");
        leave.Head.Remark.ShouldBe("u002(2026/10/1 11:00:05): 收到");

        var att = new WeComAttendanceControl(4, Range("hour", "2026-10-02 09:00", "2026-10-02 11:00", 7200));
        var outing = MapWith(4, With(att: att)).Outings.Rows.Single();
        outing.Head.Reason.ShouldBe("外出事由");
        outing.Location.ShouldBe("客户处");

        var trip = MapWith(3, With(att: new WeComAttendanceControl(3, Range("halfday", "2026-10-02 00:00", "2026-10-03 12:00", 172800)))).Trips.Rows.Single();
        trip.Head.Reason.ShouldBe("出差事由");
        trip.Destination.ShouldBe("上海");

        MapWith(2, With(fix: new WeComPunchCorrection("下班", Utc("2026-10-02 18:30")))).Makeups.Rows.Single().Head.Reason.ShouldBe("补卡事由");
    }

    [Fact]
    public void Without_a_field_map_or_extras_the_display_fields_stay_empty()
    {
        var att = new WeComAttendanceControl(4, Range("hour", "2026-10-02 09:00", "2026-10-02 11:00", 7200));
        var head = Map(4, Approval(att: att)).Outings.Rows.Single().Head;
        head.Reason.ShouldBeNull();
        head.Remark.ShouldBeNull();
        head.ApprovalComment.ShouldBeNull();

        var fields = ApprovalFieldMap.Normalize(null, null, ["r2"], ["loc"], null, null, null);
        var outing = WeComRowMapper.MapApprovals(new[] { (4, Approval(att: att)) }, Names, Tz, fields).Outings.Rows.Single();
        outing.Head.Reason.ShouldBeNull();
        outing.Location.ShouldBeNull();
    }

    [Theory]
    [InlineData(1, WeComApprovalStatus.Pending)]
    [InlineData(2, WeComApprovalStatus.Approved)]
    [InlineData(3, WeComApprovalStatus.Rejected)]
    [InlineData(4, WeComApprovalStatus.Revoked)]
    [InlineData(6, WeComApprovalStatus.RevokedAfterApproval)]
    [InlineData(7, WeComApprovalStatus.Revoked)]   // 已删除的审批不计入
    public void Approval_status_codes_map_to_the_import_status(int code, WeComApprovalStatus expected)
    {
        var res = Map(4, Approval(code, att: new WeComAttendanceControl(4, Range("hour", "2026-10-02 09:00", "2026-10-02 11:00", 7200))));
        var head = res.Outings.Rows.Single().Head;
        head.Status.ShouldBe(expected);
        head.ExternalRecordId.ShouldBe("SP1");
        head.Account.ShouldBe("u001");
        head.ApplicantName.ShouldBe("测试甲");
        head.SubmittedLocal.ShouldBe(DateTime.Parse("2026-10-01 09:00"));
        head.CompletedLocal.ShouldBe(DateTime.Parse("2026-10-01 10:30"));
        head.Reason.ShouldBeNull();
        head.FromApi.ShouldBeTrue();
    }

    [Fact]
    public void Unknown_status_is_reported_not_imported()
    {
        var res = Map(4, Approval(5, att: new WeComAttendanceControl(4, Range("hour", "2026-10-02 09:00", "2026-10-02 11:00", 7200))));
        res.Outings.Rows.ShouldBeEmpty();
        var item = res.Unrecognized.Single();
        item.Type.ShouldBe(SyncRunItemType.UnrecognizedApproval);
        item.WeComAccount.ShouldBe("u001");
        item.Message.ShouldContain("SP1");
    }

    [Fact]
    public void Hourly_leave_keeps_the_clock_times_and_stated_hours()
    {
        var res = Map(1, Approval(vac: new WeComVacation("事假", Range("hour", "2026-10-02 09:00", "2026-10-02 11:30", 9000))));
        var row = res.Leaves.Rows.Single();
        row.Granularity.ShouldBe(RequestGranularity.Hourly);
        row.LeaveTypeText.ShouldBe("事假");
        row.Category.ShouldBeNull();
        row.StartLocal.ShouldBe(DateTime.Parse("2026-10-02 09:00"));
        row.EndLocal.ShouldBe(DateTime.Parse("2026-10-02 11:30"));
        row.DateFrom.ShouldBe(new DateOnly(2026, 10, 2));
        row.StatedUnit.ShouldBe(DurationUnit.Hours);
        row.StatedDuration.ShouldBe(2.5m);
        row.StatedText.ShouldBe("2.5小时");
    }

    // 企微按半天编码：开始、结束都是所在那个半天的起点（00:00 上午、12:00 下午），结束指最后一个半天本身
    [Theory]
    [InlineData("2026-10-02 00:00", "2026-10-02 12:00", "2026-10-02", DayPart.Morning, "2026-10-02", DayPart.Afternoon, 86400, 1, "1天")]
    [InlineData("2026-10-02 12:00", "2026-10-02 12:00", "2026-10-02", DayPart.Afternoon, "2026-10-02", DayPart.Afternoon, 43200, 0.5, "0.5天")]
    [InlineData("2026-10-02 00:00", "2026-10-02 00:00", "2026-10-02", DayPart.Morning, "2026-10-02", DayPart.Morning, 43200, 0.5, "0.5天")]
    [InlineData("2026-10-02 12:00", "2026-10-04 00:00", "2026-10-02", DayPart.Afternoon, "2026-10-04", DayPart.Morning, 172800, 2, "2天")]
    public void Halfday_leave_folds_times_into_day_parts(string begin, string end, string from, DayPart sp, string to, DayPart ep, long sec, double days, string text)
    {
        var res = Map(1, Approval(vac: new WeComVacation("年假", Range("halfday", begin, end, sec))));
        var row = res.Leaves.Rows.Single();
        row.Granularity.ShouldBe(RequestGranularity.HalfDay);
        row.DateFrom.ShouldBe(DateOnly.Parse(from));
        row.StartPart.ShouldBe(sp);
        row.DateTo.ShouldBe(DateOnly.Parse(to));
        row.EndPart.ShouldBe(ep);
        row.StatedUnit.ShouldBe(DurationUnit.Days);
        row.StatedDuration.ShouldBe((decimal)days);
        row.StatedText.ShouldBe(text);
    }

    [Fact]
    public void Stated_hours_drop_trailing_zeros_and_round_to_two_decimals()
    {
        var eight = Map(1, Approval(vac: new WeComVacation("事假", Range("hour", "2026-10-02 09:00", "2026-10-02 17:00", 28800)))).Leaves.Rows.Single();
        eight.StatedText.ShouldBe("8小时");
        var odd = Map(1, Approval(vac: new WeComVacation("事假", Range("hour", "2026-10-02 09:00", "2026-10-02 10:15", 4500)))).Leaves.Rows.Single();
        odd.StatedText.ShouldBe("1.25小时");
    }

    [Fact]
    public void Outing_needs_an_hourly_range()
    {
        var ok = Map(4, Approval(att: new WeComAttendanceControl(4, Range("hour", "2026-10-02 09:00", "2026-10-02 11:00", 7200))));
        var row = ok.Outings.Rows.Single();
        row.StartLocal.ShouldBe(DateTime.Parse("2026-10-02 09:00"));
        row.Location.ShouldBeNull();
        row.StatedText.ShouldBe("2小时");

        var half = Map(4, Approval(att: new WeComAttendanceControl(4, Range("halfday", "2026-10-02 00:00", "2026-10-02 12:00", 43200))));
        half.Outings.Rows.ShouldBeEmpty();
        half.Unrecognized.Single().Type.ShouldBe(SyncRunItemType.UnrecognizedApproval);
    }

    [Theory]
    [InlineData("halfday", "2026-10-02 12:00", "2026-10-02 12:00", "2026-10-02", DayPart.Afternoon, "2026-10-02", DayPart.Afternoon)]
    [InlineData("halfday", "2026-10-02 00:00", "2026-10-04 12:00", "2026-10-02", DayPart.Morning, "2026-10-04", DayPart.Afternoon)]
    [InlineData("hour", "2026-10-02 14:00", "2026-10-03 00:00", "2026-10-02", DayPart.Afternoon, "2026-10-02", DayPart.Afternoon)]
    [InlineData("hour", "2026-10-02 09:00", "2026-10-02 18:00", "2026-10-02", DayPart.Morning, "2026-10-02", DayPart.Afternoon)]
    public void Business_trip_folds_ranges_into_day_parts(string type, string begin, string end, string from, DayPart sp, string to, DayPart ep)
    {
        var res = Map(3, Approval(att: new WeComAttendanceControl(3, Range(type, begin, end, 43200))));
        var row = res.Trips.Rows.Single();
        row.DateFrom.ShouldBe(DateOnly.Parse(from));
        row.StartPart.ShouldBe(sp);
        row.DateTo.ShouldBe(DateOnly.Parse(to));
        row.EndPart.ShouldBe(ep);
        row.Destination.ShouldBeNull();
    }

    [Theory]
    [InlineData("2026-10-01", "2026-10-01")]    // 跨夜班凌晨补的下班卡归前一天的班
    [InlineData(null, "2026-10-02")]            // 旧版控件没有考勤日，按补卡时刻的日期
    public void Makeup_day_follows_the_approval_attendance_day(string? day, string expected)
    {
        var dayUtc = day == null ? (DateTime?)null : Utc(day + " 00:00");
        var row = Map(2, Approval(fix: new WeComPunchCorrection("下班-未打卡", Utc("2026-10-02 08:00"), dayUtc))).Makeups.Rows.Single();
        row.Date.ShouldBe(DateOnly.Parse(expected));
        row.PunchLocal.ShouldBe(DateTime.Parse("2026-10-02 08:00"));
    }

    [Theory]
    [InlineData("上班", PunchType.CheckIn)]
    [InlineData("下班（18:00）", PunchType.CheckOut)]
    [InlineData("外出", null)]
    [InlineData("", null)]
    public void Makeup_side_follows_the_slot_prefix(string state, PunchType? expected)
    {
        var res = Map(2, Approval(fix: new WeComPunchCorrection(state, Utc("2026-10-02 08:58"))));
        var row = res.Makeups.Rows.Single();
        row.PunchType.ShouldBe(expected);
        row.Date.ShouldBe(new DateOnly(2026, 10, 2));
        row.PunchLocal.ShouldBe(DateTime.Parse("2026-10-02 08:58"));
        row.SlotText.ShouldBe(state.Length == 0 ? null : state);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Missing_control_is_reported_not_imported(int recordType)
    {
        var res = Map(recordType, Approval());
        res.Leaves.Rows.Count.ShouldBe(0);
        res.Outings.Rows.Count.ShouldBe(0);
        res.Trips.Rows.Count.ShouldBe(0);
        res.Makeups.Rows.Count.ShouldBe(0);
        var item = res.Unrecognized.Single();
        item.Type.ShouldBe(SyncRunItemType.UnrecognizedApproval);
        item.Message.ShouldContain("SP1");
    }

    [Theory]
    // 日子全在开始同步之前：不要
    [InlineData("2026-09-28 09:00", "2026-09-30 18:00", false)]
    // 开始同步前提交、跨进开始同步那天：要
    [InlineData("2026-09-30 09:00", "2026-10-01 18:00", true)]
    // 日子在开始同步之后：要
    [InlineData("2026-10-02 09:00", "2026-10-02 11:00", true)]
    public void Approvals_whose_days_all_precede_sync_from_are_dropped(string begin, string end, bool kept)
    {
        var rows = Map(1, Approval(vac: new WeComVacation("事假", Range("hour", begin, end, 3600)))).Within(new DateOnly(2026, 10, 1), null);

        rows.Leaves.Rows.Count.ShouldBe(kept ? 1 : 0);
    }

    [Theory]
    // 周期 10 月、前后各 1 个月：范围 9/1–11/30
    [InlineData(1, "2026-09-01 09:00", "2026-09-01 11:00", true)]
    [InlineData(1, "2026-11-30 09:00", "2026-11-30 11:00", true)]
    [InlineData(1, "2026-08-31 09:00", "2026-08-31 11:00", false)]
    [InlineData(1, "2026-12-01 09:00", "2026-12-01 11:00", false)]
    // 跨进范围：要
    [InlineData(1, "2026-08-31 09:00", "2026-09-01 11:00", true)]
    // 只同步当月：相邻月份的单不要
    [InlineData(0, "2026-09-30 09:00", "2026-09-30 11:00", false)]
    [InlineData(0, "2026-10-01 09:00", "2026-10-01 11:00", true)]
    public void Period_sync_keeps_approvals_whose_days_touch_the_range(int months, string begin, string end, bool kept)
    {
        var window = WeComSyncWindow.ForPeriodApprovals(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), months, null, Utc("2026-11-06 09:00"), Tz);

        var rows = Map(1, Approval(vac: new WeComVacation("事假", Range("hour", begin, end, 3600)))).Within(window.From, window.To);

        rows.Leaves.Rows.Count.ShouldBe(kept ? 1 : 0);
    }

    [Theory]
    // 手动范围 10/1–10/2：日子落在范围之后的不要
    [InlineData("2026-10-03 09:00", "2026-10-03 11:00", false)]
    // 跨出范围末尾：要
    [InlineData("2026-10-02 09:00", "2026-10-03 11:00", true)]
    // 跨进范围开头：要
    [InlineData("2026-09-30 09:00", "2026-10-01 11:00", true)]
    public void Approvals_outside_a_manual_date_range_are_dropped(string begin, string end, bool kept)
    {
        var rows = Map(1, Approval(vac: new WeComVacation("事假", Range("hour", begin, end, 3600)))).Within(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 2));

        rows.Leaves.Rows.Count.ShouldBe(kept ? 1 : 0);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;
using JcStack.Attendance.Sync;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Punch;

public class WeComLiveSelection_Tests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.CreateCustomTimeZone("utc8", TimeSpan.FromHours(8), "utc8", "utc8");

    [Theory]
    [InlineData(3, 5, WeComLiveUnavailableReason.None)]
    [InlineData(0, 5, WeComLiveUnavailableReason.None)]
    [InlineData(3, 0, WeComLiveUnavailableReason.None)]
    [InlineData(0, 0, WeComLiveUnavailableReason.NoData)]
    public void Reason_Is_No_Data_Only_When_Both_Answers_Are_Empty(int reports, int punches, WeComLiveUnavailableReason expected)
        => WeComLiveSelection.Decide(reports, punches).ShouldBe(expected);

    [Theory]
    [InlineData("2026-10-01", "2026-10-31", "2026-10-15", "2026-10-01", "2026-10-15")]
    [InlineData("2026-10-01", "2026-10-31", "2026-10-31", "2026-10-01", "2026-10-31")]
    [InlineData("2026-10-01", "2026-10-31", "2026-12-01", "2026-10-01", "2026-10-31")]
    [InlineData("2026-10-01", "2026-10-31", "2026-10-01", "2026-10-01", "2026-10-01")]
    public void Range_Stops_At_The_Earlier_Of_Period_End_And_Today(string from, string to, string today, string expectedFrom, string expectedTo)
        => WeComLiveQuery.Range(DateOnly.Parse(from), DateOnly.Parse(to), DateOnly.Parse(today)).ShouldBe((DateOnly.Parse(expectedFrom), DateOnly.Parse(expectedTo)));

    [Fact]
    public void Range_Is_Empty_Before_The_Period_Starts()
        => WeComLiveQuery.Range(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), new DateOnly(2026, 10, 31)).ShouldBeNull();

    [Theory]
    [InlineData("2026-10-01", "2026-10-30", 1)]
    [InlineData("2026-10-01", "2026-10-31", 2)]
    [InlineData("2026-10-01", "2026-11-29", 2)]
    [InlineData("2026-10-01", "2026-11-30", 3)]
    public void Day_Reports_Are_Split_At_Thirty_Local_Days(string from, string to, int segments)
    {
        var parts = WeComLiveQuery.ReportSegments(DateOnly.Parse(from), DateOnly.Parse(to), Tz);
        parts.Count.ShouldBe(segments);
        parts.ShouldAllBe(p => (p.ToUtc - p.FromUtc).TotalDays <= 30);
        parts[0].FromUtc.ShouldBe(new DateTime(2026, 9, 30, 16, 0, 0, DateTimeKind.Utc));
        var dayAfterEnd = DateTime.SpecifyKind(DateOnly.Parse(to).AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-8), DateTimeKind.Utc);
        parts[^1].ToUtc.ShouldBe(dayAfterEnd);
        for (var i = 1; i < parts.Count; i++) parts[i].FromUtc.ShouldBe(parts[i - 1].ToUtc);
    }

    [Fact]
    public void Punch_Window_Reaches_One_Day_Past_The_End_For_Night_Shift_Out_Punches()
    {
        var parts = WeComLiveQuery.PunchSegments(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 30), Tz);
        parts.Count.ShouldBe(2);
        parts[^1].ToUtc.ShouldBe(new DateTime(2026, 10, 31, 16, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void Punches_Seen_In_Two_Windows_Count_Once()
    {
        var at = new DateTime(2026, 10, 1, 1, 0, 0, DateTimeKind.Utc);
        WeComPunchDetail P(DateTime t) => new("g", "上班打卡", "", t, null, "", "", "", "", "");
        var merged = WeComLiveQuery.MergePunches(new[] { P(at), P(at.AddHours(9)), P(at) });
        merged.Select(p => p.CheckinTimeUtc).ShouldBe(new[] { at, at.AddHours(9) });
    }

    [Fact]
    public void Missed_Punches_At_The_Same_Scheduled_Moment_Are_Both_Kept()
    {
        var at = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        WeComPunchDetail P(string type) => new("g", type, "未打卡", at, at, "", "", "", "", "");
        WeComLiveQuery.MergePunches(new[] { P("下班打卡"), P("上班打卡"), P("上班打卡") }).Count.ShouldBe(2);
    }

    [Fact]
    public void Day_Reports_Count_Once_Per_Local_Day_Within_The_Range()
    {
        static WeComDayReport Day(string utc) => new(DateTime.Parse(utc, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal),
            "", "", 0, Array.Empty<WeComShiftSegment>(), 0, 0, 0, null, null, Array.Empty<WeComDayReportException>(), 0, Array.Empty<WeComDayReportSpItem>());

        var merged = WeComLiveQuery.MergeReports(
            new[] { Day("2026-09-30T16:00:00"), Day("2026-10-30T16:00:00"), Day("2026-10-30T16:00:00"), Day("2026-10-31T16:00:00") },
            new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), Tz);

        merged.Select(r => r.Date.Day).ShouldBe(new[] { 30, 30 });
        merged.Select(r => r.Date.Month).ShouldBe(new[] { 9, 10 });
    }

    [Fact]
    public void Rows_Attributed_Outside_The_Range_Are_Dropped()
    {
        var cols = new List<WeComRawColumn> { new(null, "日期") };
        WeComRawTableRow Row(int day) => new(new DateOnly(2026, 10, day), new List<WeComRawCell?> { null });
        var table = new WeComRawTable(cols, new[] { Row(1), Row(15), Row(16) });
        WeComLiveQuery.KeepDays(table, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 15)).Rows.Select(r => r.Date.Day).ShouldBe(new[] { 1, 15 });
    }

    [Theory]
    [InlineData("wecom/checkin/getcheckin_daydata 45009 api freq out of limit", WeComLiveFailureKind.RateLimited, "45009")]
    [InlineData("wecom/checkin/getcheckindata 60020 not allow to access from your ip", WeComLiveFailureKind.IpNotAllowed, "60020")]
    [InlineData("wecom/checkin/getcheckindata 40014 invalid access_token", WeComLiveFailureKind.Other, "40014")]
    [InlineData("wecom/checkin/getcheckindata network error", WeComLiveFailureKind.Unreachable, "network")]
    [InlineData("wecom/checkin/getcheckindata timeout", WeComLiveFailureKind.Unreachable, "timeout")]
    [InlineData("wecom/checkin/getcheckindata HTTP 502", WeComLiveFailureKind.Unreachable, "HTTP 502")]
    [InlineData("wecom/checkin/getcheckindata invalid response", WeComLiveFailureKind.Unreadable, "invalid")]
    public void Failure_Is_Classified_By_Error_Code_Without_Echoing_Message(string detail, WeComLiveFailureKind kind, string code)
        => WeComLiveFailure.Classify(detail).ShouldBe(new WeComLiveFailure(kind, code));

    private static LeaveRequest Leave(DateOnly from, DateOnly to, DayPart? sp, DayPart? ep, string? category, LeaveType type = LeaveType.Paternity, decimal duration = 3, DurationUnit unit = DurationUnit.Days)
        => new LeaveRequest(Guid.NewGuid(), null, Guid.NewGuid(), "sp", null).SetDetails(type, category, RequestGranularity.HalfDay, from, to, sp, ep, null, null, "事假、年假8小时", duration, unit);

    [Fact]
    public void Leave_Text_Repeats_On_Every_Covered_Day_Within_The_Range()
    {
        var line = WeComLiveRequestText.Of(Leave(new DateOnly(2026, 10, 6), new DateOnly(2026, 10, 8), DayPart.Morning, DayPart.Afternoon, "陪产假"), Tz);
        line.Range.ShouldBe("10/6 上午 - 10/8 下午");
        var byDay = WeComLiveRequestText.ByDay(new[] { line }, new DateOnly(2026, 10, 7), new DateOnly(2026, 10, 31));
        byDay.Keys.OrderBy(d => d).ShouldBe(new[] { new DateOnly(2026, 10, 7), new DateOnly(2026, 10, 8) });
        byDay[new DateOnly(2026, 10, 7)].ShouldBe("陪产假3.0天（10/6 上午 - 10/8 下午）");
    }

    [Fact]
    public void Several_Requests_On_One_Day_Are_Joined_In_Order()
    {
        var trip = new BusinessTripRequest(Guid.NewGuid(), null, Guid.NewGuid(), "sp2", null)
            .SetDetails(new DateOnly(2026, 10, 6), new DateOnly(2026, 10, 6), DayPart.Afternoon, DayPart.Afternoon, "上海", "0.5天", 0.5m, DurationUnit.Days);
        var lines = new[]
        {
            WeComLiveRequestText.Of(Leave(new DateOnly(2026, 10, 6), new DateOnly(2026, 10, 6), DayPart.Morning, DayPart.Morning, null, LeaveType.Personal, 0.5m), Tz),
            WeComLiveRequestText.Of(trip, Tz),
        };
        WeComLiveRequestText.ByDay(lines, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31))[new DateOnly(2026, 10, 6)]
            .ShouldBe("事假0.5天（10/6 上午 - 10/6 上午）、出差0.5天（10/6 下午 - 10/6 下午）");
    }

    [Fact]
    public void Outing_Text_Uses_Local_Clock_Times()
    {
        var outing = new OutingRequest(Guid.NewGuid(), null, Guid.NewGuid(), "sp3", null).SetDetails(
            new DateOnly(2026, 10, 6), new DateOnly(2026, 10, 6),
            new DateTime(2026, 10, 6, 1, 0, 0, DateTimeKind.Utc), new DateTime(2026, 10, 6, 3, 30, 0, DateTimeKind.Utc), "客户", "2.5小时", 2.5m, DurationUnit.Hours);
        WeComLiveRequestText.Of(outing, Tz).ShouldBe(new WeComLiveRequestLine("外出", "2.5小时", "10/6 09:00 - 10/6 11:30", new DateOnly(2026, 10, 6), new DateOnly(2026, 10, 6)));
    }

    [Fact]
    public void Hourly_Leave_Uses_The_Request_Number_Not_The_Stated_Text()
    {
        var leave = new LeaveRequest(Guid.NewGuid(), null, Guid.NewGuid(), "sp4", null).SetDetails(
            LeaveType.Personal, null, RequestGranularity.Hourly, new DateOnly(2026, 10, 29), new DateOnly(2026, 10, 29), null, null,
            new DateTime(2026, 10, 29, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 10, 29, 9, 30, 0, DateTimeKind.Utc), "事假、年假8小时", 8m, DurationUnit.Hours);
        var byDay = WeComLiveRequestText.ByDay(new[] { WeComLiveRequestText.Of(leave, Tz) }, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31));

        byDay[new DateOnly(2026, 10, 29)].ShouldBe("事假8.0小时（10/29 08:00 - 10/29 17:30）");
    }

    [Fact]
    public void Makeup_Text_Shows_The_Punch_Time_On_Its_Day()
    {
        var makeup = new MakeupRequest(Guid.NewGuid(), null, Guid.NewGuid(), "sp5", null)
            .SetDetails(new DateOnly(2026, 10, 10), null, null, new DateTime(2026, 10, 10, 3, 40, 0, DateTimeKind.Utc));
        var byDay = WeComLiveRequestText.ByDay(new[] { WeComLiveRequestText.Of(makeup, Tz) }, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31));

        byDay.Keys.ShouldBe(new[] { new DateOnly(2026, 10, 10) });
        byDay[new DateOnly(2026, 10, 10)].ShouldBe("补卡申请（10-10 11:40）");
    }
}

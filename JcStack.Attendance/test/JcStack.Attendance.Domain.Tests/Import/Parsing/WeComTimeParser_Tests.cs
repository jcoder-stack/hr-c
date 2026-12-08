using System;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Parsing;

public class WeComTimeParser_Tests
{
    [Theory]
    [InlineData("2026/08/31 星期一", 2026, 8, 31)]
    [InlineData("2026/8/4", 2026, 8, 4)]
    [InlineData("2026/8/28 07:14:13", 2026, 8, 28)]
    public void Should_Parse_Leading_Date(string text, int y, int m, int d)
    {
        WeComTimeParser.TryParseDate(text, out var date).ShouldBeTrue();
        date.ShouldBe(new DateOnly(y, m, d));
    }

    [Theory]
    [InlineData("2026/8/28 07:14:13", 28, 7, 14, 13)]
    [InlineData("2026/8/4 23:59", 4, 23, 59, 0)]
    public void Should_Parse_DateTime_With_Optional_Seconds(string text, int day, int h, int mi, int s)
    {
        WeComTimeParser.TryParseDateTime(text, out var local).ShouldBeTrue();
        local.ShouldBe(new DateTime(2026, 8, day, h, mi, s));
        local.Kind.ShouldBe(DateTimeKind.Unspecified);
    }

    [Theory]
    [InlineData("08:27", 8, 27, false)]
    [InlineData("次日03:58", 3, 58, true)]
    public void Should_Parse_Clock_With_NextDay_Prefix(string text, int h, int m, bool nextDay)
    {
        WeComTimeParser.TryParseClock(text, out var time, out var next).ShouldBeTrue();
        time.ShouldBe(new TimeSpan(h, m, 0));
        next.ShouldBe(nextDay);
    }

    [Theory]
    [InlineData("2026/8/28 上午", 28, DayPart.Morning)]
    [InlineData("2026/8/29 下午", 29, DayPart.Afternoon)]
    public void Should_Parse_HalfDay(string text, int day, DayPart part)
    {
        WeComTimeParser.TryParseHalfDay(text, out var date, out var p).ShouldBeTrue();
        date.ShouldBe(new DateOnly(2026, 8, day)); p.ShouldBe(part);
    }

    [Theory]
    [InlineData("6小时", 6, DurationUnit.Hours)]
    [InlineData("4.4小时", 4.4, DurationUnit.Hours)]
    [InlineData("1天", 1, DurationUnit.Days)]
    [InlineData("1.5天", 1.5, DurationUnit.Days)]
    public void Should_Parse_Duration(string text, double value, DurationUnit unit)
    {
        WeComTimeParser.TryParseDuration(text, out var v, out var u).ShouldBeTrue();
        v.ShouldBe((decimal)value); u.ShouldBe(unit);
    }

    [Theory]
    [InlineData("已通过", WeComApprovalStatus.Approved)]
    [InlineData("已撤销", WeComApprovalStatus.Revoked)]
    [InlineData("通过后撤销", WeComApprovalStatus.RevokedAfterApproval)]
    [InlineData("已驳回", WeComApprovalStatus.Rejected)]
    [InlineData("审批中", WeComApprovalStatus.Pending)]   // 审批中要认得出来，才能跳过而不是整行报错
    public void Should_Parse_Approval_Status(string text, WeComApprovalStatus expected)
    {
        WeComTimeParser.TryParseApprovalStatus(text, out var s).ShouldBeTrue();
        s.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Date", "--")]
    [InlineData("Date", "")]
    [InlineData("Date", null)]
    [InlineData("Date", "星期一")]
    [InlineData("Clock", "--")]
    [InlineData("Clock", "")]
    [InlineData("Clock", "未打卡")]
    [InlineData("DateTime", "2026/8/28 上午")]
    [InlineData("HalfDay", "2026/8/28 08:00")]
    [InlineData("Duration", "3周")]
    [InlineData("ApprovalStatus", "莫名其妙")]
    public void Should_Reject_Text_Of_Another_Shape(string parser, string? text)
    {
        var parsed = parser switch
        {
            "Date" => WeComTimeParser.TryParseDate(text, out _),
            "Clock" => WeComTimeParser.TryParseClock(text!, out _, out _),
            "DateTime" => WeComTimeParser.TryParseDateTime(text!, out _),
            "HalfDay" => WeComTimeParser.TryParseHalfDay(text!, out _, out _),
            "Duration" => WeComTimeParser.TryParseDuration(text!, out _, out _),
            "ApprovalStatus" => WeComTimeParser.TryParseApprovalStatus(text!, out _),
            _ => throw new ArgumentOutOfRangeException(nameof(parser)),
        };
        parsed.ShouldBeFalse();
    }

    [Theory]
    [InlineData("统计时间:08-01 ～ 08-31     制表时间:2026-09-04 15:16(UTC+8)", 8)]
    [InlineData("制表时间:2026-09-04 15:16(UTC-5)", -5)]
    [InlineData("打卡详情", null)]
    public void Should_Extract_Utc_Offset_From_Header(string text, int? expected) => WeComTimeParser.ParseUtcOffsetHours(text).ShouldBe(expected);
}

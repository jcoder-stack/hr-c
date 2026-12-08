using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Policy;
using JcStack.AttendanceHost.Holidays;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Xunit;

namespace JcStack.AttendanceHost.Holidays;

/// <summary>按录制的响应校验分类，不打真网：数据源是有封禁规则的免费服务，
/// 测试不该成为它的流量来源，而这里要验的本来就是解析而非连通性。</summary>
public class AilccStatutoryHolidayFeed_Tests
{
    // 年度接口：wage=3 是法定节假日本身，wage=2 是调休放出来的假，补班一条都不给
    private const string YearJson = """
    {"code":0,"holiday":{
      "01-01":{"holiday":true,"name":"元旦节（休）","wage":3,"date":"2026-01-01"},
      "01-02":{"holiday":true,"name":"元旦节（休）","wage":2,"date":"2026-01-02"},
      "10-01":{"holiday":true,"name":"国庆节（休）","wage":3,"date":"2026-10-01"},
      "12-31":{"holiday":true,"name":"跨年（休）","wage":2,"date":"2027-01-01"}
    }}
    """;

    // ICS：补班日与节气民俗混在一起，只有补班以「（班）」结尾
    private const string Ics = """
    BEGIN:VCALENDAR
    BEGIN:VEVENT
    DTSTART;VALUE=DATE:20260104
    SUMMARY:元旦节（班）
    END:VEVENT
    BEGIN:VEVENT
    DTSTART;VALUE=DATE:20260105
    SUMMARY:小寒
    END:VEVENT
    BEGIN:VEVENT
    DTSTART;VALUE=DATE:20260202
    SUMMARY:湿地日
    END:VEVENT
    BEGIN:VEVENT
    DTSTART;VALUE=DATE:20250104
    SUMMARY:元旦节（班）
    END:VEVENT
    END:VCALENDAR
    """;

    private static AilccStatutoryHolidayFeed Feed(string ics = Ics)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([]).Build();
        return new AilccStatutoryHolidayFeed(new StubFactory(ics), configuration);
    }

    [Fact]
    public async Task Should_Split_Statutory_Days_From_Shifted_Days_And_Keep_Makeup_Workdays()
    {
        var entries = await Feed().GetAsync(2026);

        var byDate = entries.ToDictionary(e => e.Date, e => e.Type);
        byDate[new DateOnly(2026, 1, 1)].ShouldBe(HolidayEntryType.Public);              // wage 3
        byDate[new DateOnly(2026, 1, 2)].ShouldBe(HolidayEntryType.RestCompensation);    // wage 2
        byDate[new DateOnly(2026, 10, 1)].ShouldBe(HolidayEntryType.Public);
        // 补班只有 ICS 有；少了它，那天（周日）会被当成休息日，全公司不排班而人要来上班
        byDate[new DateOnly(2026, 1, 4)].ShouldBe(HolidayEntryType.WorkdayCompensation);
    }

    [Fact]
    public async Task Should_Drop_Solar_Terms_And_Other_Years()
    {
        var entries = await Feed().GetAsync(2026);
        var dates = entries.Select(e => e.Date).ToHashSet();

        // 节气与民俗也在同一份 ICS 里，放进考勤日历会让「湿地日」变成节假日
        dates.ShouldNotContain(new DateOnly(2026, 1, 5));
        dates.ShouldNotContain(new DateOnly(2026, 2, 2));
        // ICS 一次给五年、年度接口也会带出跨年那天，都要按年份滤掉
        entries.ShouldAllBe(e => e.Date.Year == 2026);
        entries.Select(e => e.Date).ShouldBeInOrder();
    }

    // 数据源各年写法不一：2024–2026 是全角括号，2027 是半角括号。认不出补班日的话，那天全公司不排班而人要来上班
    [Theory]
    [InlineData("春节（班）")]
    [InlineData("春节(班)")]
    public async Task Should_Recognize_Makeup_Workdays_In_Either_Bracket_Width(string summary)
    {
        var ics = $"""
        BEGIN:VEVENT
        DTSTART;VALUE=DATE:20260214
        SUMMARY:{summary}
        END:VEVENT
        """;

        var entries = await Feed(ics).GetAsync(2026);

        entries.Single(e => e.Date == new DateOnly(2026, 2, 14)).Type.ShouldBe(HolidayEntryType.WorkdayCompensation);
    }

    private sealed class StubFactory(string ics) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new StubHandler(ics));
    }

    private sealed class StubHandler(string ics) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/ics") ? ics : YearJson)
            });
    }
}

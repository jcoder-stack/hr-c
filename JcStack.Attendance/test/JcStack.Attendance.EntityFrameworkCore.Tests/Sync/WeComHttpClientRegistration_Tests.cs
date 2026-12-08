using System;
using System.Net.Http;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComHttpClientRegistration_Tests : AttendanceEntityFrameworkCoreTestBase
{
    [Fact]
    public void The_WeCom_http_client_points_at_the_official_endpoint_by_default()
    {
        var client = GetRequiredService<IHttpClientFactory>().CreateClient("WeCom");

        client.BaseAddress.ShouldBe(new Uri("https://qyapi.weixin.qq.com/cgi-bin/"));
        client.Timeout.ShouldBe(TimeSpan.FromSeconds(60));
    }
}

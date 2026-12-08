using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Localization;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Sync;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Localization;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class WeComLiveRecordsReader_Tests
{
    private static readonly WeComConnection Connection = new("corp-secret-id", "app-secret-value", new DateOnly(2026, 1, 1));
    private static readonly WeComLivePerson Person = new("甲", "u001", "部门", "专员", "E1");
    private static readonly IReadOnlyDictionary<DateOnly, string> NoRequests = new Dictionary<DateOnly, string>();
    private static readonly DateOnly From = new(2026, 10, 1);
    private static readonly DateOnly To = new(2026, 10, 31);

    private readonly IWeComClient _client = Substitute.For<IWeComClient>();
    private readonly WeComLiveRecordsReader _reader;
    private readonly ICurrentTenant _tenant = Substitute.For<ICurrentTenant>();
    private readonly IClock _clock = Substitute.For<IClock>();

    public WeComLiveRecordsReader_Tests()
    {
        var zone = Substitute.For<ITenantTimeZoneProvider>();
        zone.GetAsync().Returns(TimeZoneInfo.CreateCustomTimeZone("utc8", TimeSpan.FromHours(8), "utc8", "utc8"));
        _clock.Now.Returns(new DateTime(2026, 11, 6, 0, 0, 0, DateTimeKind.Utc));
        var localizer = Substitute.For<IStringLocalizer<AttendanceResource>>();
        localizer[Arg.Any<string>()].Returns(c => new LocalizedString(c.Arg<string>(), c.Arg<string>()));
        localizer[Arg.Any<string>(), Arg.Any<object[]>()].Returns(c => new LocalizedString(c.Arg<string>(), c.Arg<string>() + ":" + string.Join(",", c.Arg<object[]>())));
        _reader = new WeComLiveRecordsReader(_client, zone, new MemoryCache(new MemoryCacheOptions()), _tenant, _clock, localizer);
        _client.GetDayReportsAsync(default!, default!, default, default, default).ReturnsForAnyArgs(new List<WeComDayReport> { Report() });
        _client.GetPunchDetailsAsync(default!, default!, default, default, default).ReturnsForAnyArgs(new List<WeComPunchDetail>());
    }

    private static WeComDayReport Report() => new(new DateTime(2026, 10, 1), "规则", "班次", 0, Array.Empty<WeComShiftSegment>(), 2, 0, 0, null, null,
        Array.Empty<WeComDayReportException>(), 0, Array.Empty<WeComDayReportSpItem>());

    private static BusinessException Failure(string detail) => new BusinessException(AttendanceErrorCodes.WeComRequestFailed).WithData("Detail", detail);

    [Fact]
    public async Task A_Month_Is_Fetched_In_Thirty_Day_Windows_And_Reused_For_A_Minute()
    {
        var first = await _reader.ReadAsync(Connection, Person, NoRequests, From, To);
        await _reader.ReadAsync(Connection, Person, NoRequests, From, To);

        first.Source.ShouldBe(WeComRecordsSource.Live);
        // 31 天：日报与打卡各两个窗口；第二次读缓存，客户端调用次数不变
        await _client.ReceivedWithAnyArgs(2).GetDayReportsAsync(default!, default!, default, default, default);
        await _client.ReceivedWithAnyArgs(2).GetPunchDetailsAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Another_Tenant_Does_Not_Hit_The_Cached_Answer()
    {
        _tenant.Id.Returns(Guid.NewGuid());
        await _reader.ReadAsync(Connection, Person, NoRequests, From, To);
        _tenant.Id.Returns(Guid.NewGuid());
        await _reader.ReadAsync(Connection, Person, NoRequests, From, To);

        await _client.ReceivedWithAnyArgs(4).GetDayReportsAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task A_Failed_Query_Is_Not_Cached_And_Names_Only_The_Error_Code()
    {
        var broken = true;
        _client.GetDayReportsAsync(default!, default!, default, default, default).ReturnsForAnyArgs(_ =>
            broken ? throw Failure("checkin/getcheckin_daydata 40014 invalid secret app-secret-value") : Task.FromResult<IReadOnlyList<WeComDayReport>>(new List<WeComDayReport> { Report() }));
        var failed = await _reader.ReadAsync(Connection, Person, NoRequests, From, To);

        failed.Source.ShouldBe(WeComRecordsSource.File);
        failed.Reason.ShouldBe(WeComLiveUnavailableReason.ApiFailed);
        failed.Message.ShouldContain("40014");
        failed.Message.ShouldNotContain("app-secret-value");
        failed.Message.ShouldNotContain("corp-secret-id");

        broken = false;
        (await _reader.ReadAsync(Connection, Person, NoRequests, From, To)).Source.ShouldBe(WeComRecordsSource.Live);
    }

    [Theory]
    [InlineData("checkin/getcheckin_daydata 45009 api freq out of limit", "WeComLive:RateLimited")]
    [InlineData("checkin/getcheckindata 60020 not allow to access from your ip", "WeComLive:IpNotAllowed")]
    public async Task Rate_Limit_And_Trusted_Ip_Get_Their_Own_Messages(string detail, string message)
    {
        _client.GetDayReportsAsync(default!, default!, default, default, default).ThrowsForAnyArgs(Failure(detail));
        (await _reader.ReadAsync(Connection, Person, NoRequests, From, To)).Message.ShouldBe(message);
    }

    [Fact]
    public async Task Only_Punches_Outside_The_Range_Count_As_No_Data()
    {
        _client.GetDayReportsAsync(default!, default!, default, default, default).ReturnsForAnyArgs(new List<WeComDayReport>());
        var outside = new DateTime(2026, 11, 1, 1, 0, 0, DateTimeKind.Utc);
        _client.GetPunchDetailsAsync(default!, default!, default, default, default).ReturnsForAnyArgs(
            new List<WeComPunchDetail> { new("g", "上班打卡", "", outside, null, "", "", "", "", "") });

        (await _reader.ReadAsync(Connection, Person, NoRequests, From, To)).Reason.ShouldBe(WeComLiveUnavailableReason.NoData);
    }

    [Fact]
    public async Task A_Cached_Answer_Keeps_The_Time_It_Was_Queried()
    {
        var first = await _reader.ReadAsync(Connection, Person, NoRequests, From, To);
        _clock.Now.Returns(first.QueriedAtUtc.AddSeconds(30));
        var second = await _reader.ReadAsync(Connection, Person, NoRequests, From, To);

        second.QueriedAtUtc.ShouldBe(first.QueriedAtUtc);
    }

    [Fact]
    public async Task Missing_Connection_Never_Calls_The_Api()
    {
        var result = await _reader.ReadAsync(null, Person, NoRequests, From, To);

        result.Reason.ShouldBe(WeComLiveUnavailableReason.NotConfigured);
        _client.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task Empty_Answers_Mean_No_Data_So_The_File_Is_Used()
    {
        _client.GetDayReportsAsync(default!, default!, default, default, default).ReturnsForAnyArgs(new List<WeComDayReport>());
        var result = await _reader.ReadAsync(Connection, Person, NoRequests, From, To);

        result.Reason.ShouldBe(WeComLiveUnavailableReason.NoData);
        result.Source.ShouldBe(WeComRecordsSource.File);
    }
}

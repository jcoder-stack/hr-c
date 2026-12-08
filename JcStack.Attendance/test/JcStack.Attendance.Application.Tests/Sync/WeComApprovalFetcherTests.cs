using System;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComApprovalFetcherTests
{
    private static readonly WeComConnection Connection = new("corp-1", "secret", new DateOnly(2026, 6, 28));

    private static readonly WeComApproval Approval = new("SP1", 2, "u001", new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), null, null, null, null);

    private static readonly WeComApprovalLookup Busy = new(null, -1, "service temporarily unavailable");

    private readonly IWeComClient _client = Substitute.For<IWeComClient>();
    private readonly IWeComRetryDelay _delay = Substitute.For<IWeComRetryDelay>();

    private WeComApprovalFetcher Fetcher => new(_client, _delay);

    [Fact]
    public async Task A_busy_wecom_is_retried_until_the_approval_comes_back()
    {
        _client.GetApprovalAsync(Connection, "SP1", Arg.Any<CancellationToken>())
            .Returns(Busy, Busy, new WeComApprovalLookup(Approval, 0, null));

        var lookup = await Fetcher.GetAsync(Connection, "SP1");

        lookup.Approval.ShouldBe(Approval);
        await _client.Received(3).GetApprovalAsync(Connection, "SP1", Arg.Any<CancellationToken>());
        await _delay.Received(2).DelayAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_wecom_that_stays_busy_fails_the_sync()
    {
        _client.GetApprovalAsync(Connection, "SP1", Arg.Any<CancellationToken>()).Returns(Busy);

        var error = await Should.ThrowAsync<BusinessException>(() => Fetcher.GetAsync(Connection, "SP1"));

        error.Code.ShouldBe(AttendanceErrorCodes.WeComRequestFailed);
        await _client.Received(4).GetApprovalAsync(Connection, "SP1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_approval_wecom_says_is_gone_is_not_retried()
    {
        _client.GetApprovalAsync(Connection, "SP1", Arg.Any<CancellationToken>()).Returns(new WeComApprovalLookup(null, 301025, "no data"));

        (await Fetcher.GetAsync(Connection, "SP1")).ErrCode.ShouldBe(301025);

        await _client.Received(1).GetApprovalAsync(Connection, "SP1", Arg.Any<CancellationToken>());
    }
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Volo.Abp.Guids;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Policy;

public class StatutoryHolidayFetchManager_Tests
{
    private static readonly DateTime Now = new(2026, 11, 5, 3, 0, 0, DateTimeKind.Utc);
    private const string Region = "zh-CN";

    private readonly IStatutoryHolidayYearRepository _repository = Substitute.For<IStatutoryHolidayYearRepository>();
    private readonly IClock _clock = Substitute.For<IClock>();

    public StatutoryHolidayFetchManager_Tests()
    {
        _clock.Now.Returns(Now);
    }

    private StatutoryHolidayFetchManager Create(params IStatutoryHolidayFeed[] feeds)
        => new(_repository, feeds, SimpleGuidGenerator.Instance, _clock, NullLogger<StatutoryHolidayFetchManager>.Instance);

    private static IStatutoryHolidayFeed Feed(string region, IReadOnlyList<HolidayEntry>? entries = null, Exception? error = null)
    {
        var feed = Substitute.For<IStatutoryHolidayFeed>();
        feed.Region.Returns(region);
        feed.Name.Returns("stub");
        if (error != null) feed.GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns<Task<IReadOnlyList<HolidayEntry>>>(_ => throw error);
        else feed.GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(entries ?? Array.Empty<HolidayEntry>());
        return feed;
    }

    private static HolidayEntry Entry(int month, int day)
        => new(new DateOnly(2027, month, day), HolidayEntryType.Public, "元旦", HolidayEntrySource.Statutory);

    [Fact]
    public async Task Fetch_Persists_A_Published_Year_With_Its_Entries()
    {
        var manager = Create(Feed(Region, new[] { Entry(1, 1), Entry(1, 2) }));

        var record = await manager.FetchAsync(2027, Region);

        record!.Published.ShouldBeTrue();
        record.Entries.Count.ShouldBe(2);
        record.FetchedAtUtc.ShouldBe(Now);
        await _repository.Received(1).InsertAsync(record, true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Fetch_With_No_Entries_Is_Recorded_As_Not_Published()
    {
        var manager = Create(Feed(Region));

        var record = await manager.FetchAsync(2027, Region);

        record!.Published.ShouldBeFalse();
        record.LastError.ShouldBeNull();
        await _repository.Received(1).InsertAsync(record, true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Fetch_Failure_Records_LastError_And_Keeps_The_Previous_Entries()
    {
        var cached = new StatutoryHolidayYear(Guid.NewGuid(), 2027, Region, "stub");
        cached.Succeed(Now.AddDays(-14), "stub", new[] { Entry(1, 1) });
        _repository.FindAsync(2027, Region, Arg.Any<CancellationToken>()).Returns(cached);
        var manager = Create(Feed(Region, error: new InvalidOperationException("429")));

        var record = await manager.FetchAsync(2027, Region);

        record.ShouldBeSameAs(cached);
        record!.LastError.ShouldBe("429");
        record.LastAttemptAtUtc.ShouldBe(Now);
        record.Published.ShouldBeTrue();
        record.Entries.Count.ShouldBe(1);
        await _repository.Received(1).UpdateAsync(cached, true, Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().InsertAsync(Arg.Any<StatutoryHolidayYear>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Fetch_Returns_Null_Without_Persisting_When_No_Feed_Covers_The_Region()
    {
        var manager = Create(Feed("en-US"));

        (await manager.FetchAsync(2027, Region)).ShouldBeNull();

        await _repository.DidNotReceive().InsertAsync(Arg.Any<StatutoryHolidayYear>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().UpdateAsync(Arg.Any<StatutoryHolidayYear>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh")]
    [InlineData("ZH-cn")]
    public async Task Fetch_Matches_The_Feed_By_Language_When_The_Region_Is_Spelled_Loosely(string region)
    {
        var manager = Create(Feed(Region, new[] { Entry(1, 1) }));

        (await manager.FetchAsync(2027, region)).ShouldNotBeNull();
    }
}

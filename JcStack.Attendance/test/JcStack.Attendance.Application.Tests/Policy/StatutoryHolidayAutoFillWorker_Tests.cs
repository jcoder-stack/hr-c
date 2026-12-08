using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.DependencyInjection;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Settings;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Xunit;

namespace JcStack.Attendance.Policy;

public class StatutoryHolidayAutoFillWorker_Tests
{
    private const string Region = "zh-CN";

    private readonly IStatutoryHolidayYearRepository _cache = Substitute.For<IStatutoryHolidayYearRepository>();
    private readonly IStatutoryHolidayFeed _feed = Substitute.For<IStatutoryHolidayFeed>();
    private readonly StatutoryCalendarAutoFiller _filler = Substitute.For<StatutoryCalendarAutoFiller>(null, null, null, null);
    private readonly ICurrentTenant _currentTenant = Substitute.For<ICurrentTenant>();
    private readonly ITenantStore _tenants = Substitute.For<ITenantStore>();
    private readonly IClock _clock = Substitute.For<IClock>();
    private readonly List<Guid?> _filledTenants = new();
    private Guid? _inTenant;
    private int _openUnitsOfWork;
    private readonly List<int> _openUnitsOfWorkWhileFetching = new();

    public StatutoryHolidayAutoFillWorker_Tests()
    {
        _feed.Region.Returns(Region);
        _feed.Name.Returns("stub");
        _feed.GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(ci =>
        {
            _openUnitsOfWorkWhileFetching.Add(_openUnitsOfWork);
            return Arrangement(ci.Arg<int>());
        });
        _currentTenant.Change(Arg.Any<Guid?>()).Returns(ci =>
        {
            _inTenant = ci.Arg<Guid?>();
            return Substitute.For<IDisposable>();
        });
        _tenants.GetListAsync(Arg.Any<bool>()).Returns(new List<TenantConfiguration>());
        _filler.FillAsync(Arg.Any<StatutoryHolidayYear>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _filledTenants.Add(_inTenant);
            return new StatutoryCalendarAutoFillReport(AutoFillOutcome.Filled, []);
        });
        Today(new DateOnly(2026, 11, 15));
    }

    [Theory]
    [InlineData("2026-10-31", null)]
    [InlineData("2026-11-01", 2027)]
    [InlineData("2026-12-31", 2027)]
    [InlineData("2027-01-01", 2027)]
    [InlineData("2027-01-31", 2027)]
    [InlineData("2027-02-01", null)]
    public async Task Fetches_The_Target_Year_Only_Inside_The_Window(string today, int? expectedYear)
    {
        // 11–12 月拉下一年；1 月仍拉当年，补救 12 月底才发文或前几次失败的情形
        Today(DateOnly.Parse(today));

        await RunAsync();

        if (expectedYear is { } year)
        {
            await _feed.Received(1).GetAsync(year, Arg.Any<CancellationToken>());
            await _feed.Received(1).GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        }
        else
        {
            await _feed.DidNotReceive().GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
            _filledTenants.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task A_Window_Within_One_Year_Targets_The_Following_Year()
    {
        // 本地验收会把窗口调成当天：窗口不跨年时目标年仍是下一年
        Today(new DateOnly(2026, 10, 5));

        await RunAsync(new StatutoryHolidayAutoFetchOptions { WindowStartMonth = 10, WindowStartDay = 5, WindowEndMonth = 10, WindowEndDay = 5 });

        await _feed.Received(1).GetAsync(2027, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("2026-11-14", false)]
    [InlineData("2026-11-15", true)]
    public async Task Fetches_Again_And_Fills_Only_Once_The_Interval_Since_The_Last_Attempt_Has_Passed(string today, bool fetches)
    {
        // 间隔按落库的最近尝试时刻算，宿主重启不会多请求一次
        Today(DateOnly.Parse(today));
        Cached(Unpublished(lastAttempt: new DateOnly(2026, 11, 1)));

        await RunAsync();

        if (fetches)
        {
            await _feed.Received(1).GetAsync(2027, Arg.Any<CancellationToken>());
            _filledTenants.ShouldBe(new Guid?[] { null });
        }
        else
        {
            await _feed.DidNotReceive().GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
            _filledTenants.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task A_Published_Year_Is_Not_Fetched_But_Is_Still_Filled_For_Every_Active_Tenant()
    {
        // 填充只填空日历、幂等；每天都跑，后来才打开开关或新建的租户也能补上
        var t1 = Guid.NewGuid();
        var t2 = Guid.NewGuid();
        var stopped = Guid.NewGuid();
        _tenants.GetListAsync(Arg.Any<bool>()).Returns(new List<TenantConfiguration>
        {
            new(t1, "t1"), new(t2, "t2"), new(stopped, "stopped") { IsActive = false }
        });
        var published = Published(2027);
        Cached(published);

        await RunAsync();

        await _feed.DidNotReceive().GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        _filledTenants.ShouldBe(new Guid?[] { null, t1, t2 });
        await _filler.Received(3).FillAsync(published, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_Failed_Fetch_Is_Recorded_Once_And_Nothing_Is_Filled()
    {
        // 失败不立即重试：数据源对重试风暴不宽容，等下一个间隔
        _feed.GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("feed down"));

        await RunAsync();

        await _feed.Received(1).GetAsync(2027, Arg.Any<CancellationToken>());
        await _cache.Received(1).InsertAsync(Arg.Is<StatutoryHolidayYear>(y => y.LastError == "feed down" && !y.Published), true, Arg.Any<CancellationToken>());
        _filledTenants.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Fetched_Year_Without_A_Complete_Arrangement_Is_Recorded_But_Not_Filled(bool hasDayOffs)
    {
        _feed.GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(hasDayOffs ? (IReadOnlyList<HolidayEntry>)[DayOff(2027)] : []);

        await RunAsync();

        await _feed.Received(1).GetAsync(2027, Arg.Any<CancellationToken>());
        await _cache.Received(1).InsertAsync(Arg.Is<StatutoryHolidayYear>(y => y.Published == hasDayOffs && !y.HasCompleteArrangement()), true, Arg.Any<CancellationToken>());
        _filledTenants.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("2026-11-14", false)]
    [InlineData("2026-11-15", true)]
    public async Task A_Cached_Year_With_Day_Offs_Only_Is_Fetched_Again_At_The_Interval_And_Not_Filled(string today, bool fetchesAgain)
    {
        // 只有放假没有补班的按未发布处理：照常按间隔再取，不拿去填
        Today(DateOnly.Parse(today));
        Cached(DayOffsOnly(lastAttempt: new DateOnly(2026, 11, 1)));
        _feed.GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<HolidayEntry>)[DayOff(2027)]);

        await RunAsync();

        await _feed.Received(fetchesAgain ? 1 : 0).GetAsync(2027, Arg.Any<CancellationToken>());
        _filledTenants.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_Feed_Is_Called_Outside_Any_Unit_Of_Work_And_The_Worker_Token_Reaches_Fetch_And_Fill()
    {
        using var cts = new CancellationTokenSource();

        await RunAsync(cancellationToken: cts.Token);

        _openUnitsOfWorkWhileFetching.ShouldBe([0]);
        await _feed.Received(1).GetAsync(2027, cts.Token);
        await _filler.Received(1).FillAsync(Arg.Any<StatutoryHolidayYear>(), cts.Token);
    }

    [Fact]
    public async Task One_Tenant_Failing_To_Fill_Does_Not_Stop_The_Others()
    {
        var t1 = Guid.NewGuid();
        var t2 = Guid.NewGuid();
        _tenants.GetListAsync(Arg.Any<bool>()).Returns(new List<TenantConfiguration> { new(t1, "t1"), new(t2, "t2") });
        Cached(Published(2027));
        _filler.FillAsync(Arg.Any<StatutoryHolidayYear>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (_inTenant == null || _inTenant == t1) throw new InvalidOperationException("broken");
            _filledTenants.Add(_inTenant);
            return new StatutoryCalendarAutoFillReport(AutoFillOutcome.Created, []);
        });

        await RunAsync();

        _filledTenants.ShouldBe(new Guid?[] { t2 });
    }

    [Fact]
    public async Task The_Fetch_Uses_The_Host_Region_Setting()
    {
        // 拉一次、全租户共用：法域取宿主设置，不按租户各拉一份
        var settings = Substitute.For<ISettingProvider>();
        settings.GetOrNullAsync(AttendanceSettings.HolidayRegion).Returns(_ => _inTenant == null ? "zh-Hans" : "en-US");
        var t1 = Guid.NewGuid();
        _tenants.GetListAsync(Arg.Any<bool>()).Returns(new List<TenantConfiguration> { new(t1, "t1") });

        await RunAsync(settings: settings);

        await _feed.Received(1).GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await _cache.Received(1).InsertAsync(Arg.Is<StatutoryHolidayYear>(y => y.Region == "zh-Hans"), true, Arg.Any<CancellationToken>());
        await _cache.DidNotReceive().FindAsync(Arg.Any<int>(), Arg.Is<string>(r => r != "zh-Hans"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Nothing_Is_Fetched_Or_Filled_While_Another_Instance_Holds_The_Fetch_Lock()
    {
        var distributedLock = Substitute.For<IAbpDistributedLock>();
        distributedLock.TryAcquireAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<string>() == StatutoryHolidayAutoFillWorker.FetchLockName ? null : Substitute.For<IAbpDistributedLockHandle>());

        await RunAsync(distributedLock: distributedLock);

        await _feed.DidNotReceive().GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        _filledTenants.ShouldBeEmpty();
    }

    private void Today(DateOnly today) => _clock.Now.Returns(today.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc));

    private void Cached(StatutoryHolidayYear year)
        => _cache.FindAsync(year.Year, Region, Arg.Any<CancellationToken>()).Returns(year);

    private static HolidayEntry DayOff(int year)
        => new(new DateOnly(year, 1, 1), HolidayEntryType.Public, "元旦", HolidayEntrySource.Statutory);

    private static IReadOnlyList<HolidayEntry> Arrangement(int year)
        => [DayOff(year), new(new DateOnly(year, 2, 20), HolidayEntryType.WorkdayCompensation, "春节", HolidayEntrySource.Statutory)];

    private static StatutoryHolidayYear Published(int year)
        => new StatutoryHolidayYear(Guid.NewGuid(), year, Region, "stub").Succeed(new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc), "stub", Arrangement(year));

    private static StatutoryHolidayYear DayOffsOnly(DateOnly lastAttempt)
        => new StatutoryHolidayYear(Guid.NewGuid(), 2027, Region, "stub").Succeed(lastAttempt.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc), "stub", [DayOff(2027)]);

    private static StatutoryHolidayYear Unpublished(DateOnly lastAttempt)
        => new StatutoryHolidayYear(Guid.NewGuid(), 2027, Region, "stub").Succeed(lastAttempt.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc), "stub", []);

    private Task RunAsync(StatutoryHolidayAutoFetchOptions? options = null, ISettingProvider? settings = null, IAbpDistributedLock? distributedLock = null,
        CancellationToken cancellationToken = default)
    {
        if (settings == null)
        {
            settings = Substitute.For<ISettingProvider>();
            settings.GetOrNullAsync(AttendanceSettings.HolidayRegion).Returns(Region);
        }

        var uowManager = Substitute.For<IUnitOfWorkManager>();
        uowManager.Begin(Arg.Any<AbpUnitOfWorkOptions>(), Arg.Any<bool>()).Returns(_ =>
        {
            _openUnitsOfWork++;
            var uow = Substitute.For<IUnitOfWork>();
            uow.When(u => u.Dispose()).Do(_ => _openUnitsOfWork--);
            return uow;
        });

        var tenantTimeZone = Substitute.For<ITenantTimeZoneProvider>();
        tenantTimeZone.GetAsync().Returns(TimeZoneInfo.Utc);

        if (distributedLock == null)
        {
            distributedLock = Substitute.For<IAbpDistributedLock>();
            distributedLock.TryAcquireAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
                .Returns(Substitute.For<IAbpDistributedLockHandle>());
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(settings);
        services.AddSingleton(_currentTenant);
        services.AddSingleton(_clock);
        services.AddSingleton(tenantTimeZone);
        services.AddSingleton(uowManager);
        services.AddSingleton(_tenants);
        services.AddSingleton(distributedLock);
        services.AddSingleton(new StatutoryHolidayFetchManager(_cache, [_feed], SimpleGuidGenerator.Instance, _clock, NullLogger<StatutoryHolidayFetchManager>.Instance));
        services.AddSingleton(_filler);
        var sp = services.BuildServiceProvider();

        return new TestWorker(options ?? new StatutoryHolidayAutoFetchOptions()).InvokeAsync(sp, cancellationToken);
    }

    private sealed class TestWorker : StatutoryHolidayAutoFillWorker
    {
        public TestWorker(StatutoryHolidayAutoFetchOptions options)
            : base(new AbpAsyncTimer(), Substitute.For<IServiceScopeFactory>(), Options.Create(options)) { }

        public Task InvokeAsync(IServiceProvider sp, CancellationToken cancellationToken)
        {
            LazyServiceProvider = new AbpLazyServiceProvider(sp);
            return DoWorkAsync(new PeriodicBackgroundWorkerContext(sp, cancellationToken));
        }
    }
}

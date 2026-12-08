using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp.Domain.Services;
using Volo.Abp.Guids;
using Volo.Abp.Timing;

namespace JcStack.Attendance.Policy;

/// <summary>法定放假安排的取数与缓存。应用服务与后台作业共用：作业没有登录用户，不能经过带授权的应用服务。
///
/// 取数按需触发、结果落库：这份数据一年只变一次（公告发布那天），
/// 外部数据源又是有限流与封禁规则的免费服务。缓存落库而不是放内存，是为了进程重启不丢、
/// 多实例共享，以及出网临时不通时还能拿上一次的数据顶上。</summary>
public class StatutoryHolidayFetchManager : DomainService
{
    private readonly IStatutoryHolidayYearRepository _repository;
    private readonly IEnumerable<IStatutoryHolidayFeed> _feeds;
    private readonly IGuidGenerator _guidGenerator;
    private readonly IClock _clock;
    private readonly ILogger<StatutoryHolidayFetchManager> _logger;

    public StatutoryHolidayFetchManager(IStatutoryHolidayYearRepository repository, IEnumerable<IStatutoryHolidayFeed> feeds,
        IGuidGenerator guidGenerator, IClock clock, ILogger<StatutoryHolidayFetchManager> logger)
    {
        _repository = repository;
        _feeds = feeds;
        _guidGenerator = guidGenerator;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>只读缓存，不出网。</summary>
    public virtual Task<StatutoryHolidayYear?> FindCachedAsync(int year, string region, CancellationToken cancellationToken = default)
        => _repository.FindAsync(year, region, cancellationToken);

    /// <summary>向数据源取一次并落库。没有对应法域的数据源返回 null（不是错误，是一种部署形态）；
    /// 取数异常不抛给调用方，记进 <see cref="StatutoryHolidayYear.Fail"/> 后照常返回，上次取到的条目仍然可用。</summary>
    public virtual async Task<StatutoryHolidayYear?> FetchAsync(int year, string region, CancellationToken cancellationToken = default)
    {
        var response = await QueryFeedAsync(year, region, cancellationToken);
        return response == null ? null : await RecordAsync(year, region, response, cancellationToken);
    }

    /// <summary>只出网、不碰库，供调用方把出网放在事务外。没有对应法域的数据源返回 null；
    /// 取数异常不抛，作为失败结果交给 <see cref="RecordAsync"/> 落库。</summary>
    public virtual async Task<StatutoryFeedResponse?> QueryFeedAsync(int year, string region, CancellationToken cancellationToken = default)
    {
        var feed = ResolveFeed(region);
        if (feed == null) return null;

        try
        {
            return new StatutoryFeedResponse(feed.Name, await feed.GetAsync(year, cancellationToken), null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // 不自动重试：数据源的封禁规则对重试风暴不宽容。
            _logger.LogWarning(ex, "取 {Year} 年 {Region} 法定放假安排失败（数据源 {Source}）", year, region, feed.Name);
            return new StatutoryFeedResponse(feed.Name, [], ex.Message);
        }
    }

    /// <summary>把一次取数结果落库：成功覆盖条目，失败只留痕、保留上次的条目。</summary>
    public virtual async Task<StatutoryHolidayYear> RecordAsync(int year, string region, StatutoryFeedResponse response, CancellationToken cancellationToken = default)
    {
        var cached = await _repository.FindAsync(year, region, cancellationToken);
        var record = cached ?? new StatutoryHolidayYear(_guidGenerator.Create(), year, region, response.SourceName);
        var nowUtc = _clock.Now.ToUniversalTime();
        if (response.Error == null) record.Succeed(nowUtc, response.SourceName, response.Entries);
        else record.Fail(nowUtc, response.Error);

        if (cached == null) await _repository.InsertAsync(record, autoSave: true, cancellationToken: cancellationToken);
        else await _repository.UpdateAsync(record, autoSave: true, cancellationToken: cancellationToken);
        return record;
    }

    /// <summary>同名法域优先，没有再按 <see cref="StatutoryRegion.Matches"/> 宽松匹配。</summary>
    private IStatutoryHolidayFeed? ResolveFeed(string region)
    {
        var exact = _feeds.FirstOrDefault(f => string.Equals(f.Region, region, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        return _feeds.FirstOrDefault(f => StatutoryRegion.Matches(f.Region, region));
    }
}

/// <summary>一次取数的结果。<paramref name="Error"/> 非空即失败，此时 <paramref name="Entries"/> 为空。</summary>
public sealed record StatutoryFeedResponse(string SourceName, IReadOnlyList<HolidayEntry> Entries, string? Error);

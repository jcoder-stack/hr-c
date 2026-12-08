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
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace JcStack.Attendance.Settlement;

/// <summary>一次实时查询的结论：Reason 为 None 时 Summary 与 Detail 是接口数据，否则调用方退回文件原文并展示 Message。</summary>
public sealed record WeComLiveRecordsResult(
    WeComLiveUnavailableReason Reason, string? Message, WeComRawTable? Summary, WeComRawTable? Detail, DateTime QueriedAtUtc)
{
    public WeComRecordsSource Source => Reason == WeComLiveUnavailableReason.None ? WeComRecordsSource.Live : WeComRecordsSource.File;
}

/// <summary>【企微打卡记录】页签的实时查询：只读企微接口，不写任何表；成功的结果在内存里缓存一小会儿。</summary>
public class WeComLiveRecordsReader : ITransientDependency
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(1);

    private readonly IWeComClient _client;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IMemoryCache _cache;
    private readonly ICurrentTenant _currentTenant;
    private readonly IClock _clock;
    private readonly IStringLocalizer<AttendanceResource> _localizer;

    public WeComLiveRecordsReader(IWeComClient client, ITenantTimeZoneProvider tenantTimeZone, IMemoryCache cache,
        ICurrentTenant currentTenant, IClock clock, IStringLocalizer<AttendanceResource> localizer)
    {
        _client = client; _tenantTimeZone = tenantTimeZone; _cache = cache; _currentTenant = currentTenant; _clock = clock; _localizer = localizer;
    }

    private sealed record LiveData(IReadOnlyList<WeComDayReport> Reports, IReadOnlyList<WeComPunchDetail> Punches, DateTime QueriedAtUtc);

    public virtual async Task<WeComLiveRecordsResult> ReadAsync(
        WeComConnection? connection, WeComLivePerson person, IReadOnlyDictionary<DateOnly, string> requestText,
        DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var now = _clock.Now;
        if (connection == null) return Unavailable(WeComLiveUnavailableReason.NotConfigured, _localizer["WeComLive:NotConfigured"], now);

        var zone = await _tenantTimeZone.GetAsync();
        var key = $"wecom-live:{_currentTenant.Id}:{person.Account}:{from:yyyy-MM-dd}:{to:yyyy-MM-dd}";
        if (!_cache.TryGetValue(key, out LiveData? data))
        {
            try
            {
                data = await QueryAsync(connection, person.Account, from, to, zone, now, cancellationToken);
            }
            catch (BusinessException ex) when (ex.Code == AttendanceErrorCodes.WeComRequestFailed)
            {
                return Unavailable(WeComLiveUnavailableReason.ApiFailed, FailureMessage(WeComLiveFailure.Classify(ex.Data["Detail"]?.ToString())), now);
            }
            _cache.Set(key, data, CacheDuration);
        }

        var (summary, detail) = WeComLiveRecordsAssembler.Build(person, data!.Reports, data.Punches, requestText, zone, (from, to));
        if (WeComLiveSelection.Decide(summary.Rows.Count, detail.Rows.Count) == WeComLiveUnavailableReason.NoData)
            return Unavailable(WeComLiveUnavailableReason.NoData, _localizer["WeComLive:NoData"], data.QueriedAtUtc);

        return new WeComLiveRecordsResult(WeComLiveUnavailableReason.None, null, summary, detail, data.QueriedAtUtc);
    }

    private async Task<LiveData> QueryAsync(WeComConnection connection, string account, DateOnly from, DateOnly to, TimeZoneInfo zone, DateTime queriedAt, CancellationToken ct)
    {
        var reports = new List<WeComDayReport>();
        foreach (var (segmentFrom, segmentTo) in WeComLiveQuery.ReportSegments(WeComLiveQuery.ReportFrom(from), to, zone))
            reports.AddRange(await _client.GetDayReportsAsync(connection, account, segmentFrom, segmentTo, ct));
        var punches = new List<WeComPunchDetail>();
        foreach (var (segmentFrom, segmentTo) in WeComLiveQuery.PunchSegments(from, to, zone))
            punches.AddRange(await _client.GetPunchDetailsAsync(connection, account, segmentFrom, segmentTo, ct));
        return new LiveData(WeComLiveQuery.MergeReports(reports, WeComLiveQuery.ReportFrom(from), to, zone), WeComLiveQuery.MergePunches(punches), queriedAt);
    }

    private string FailureMessage(WeComLiveFailure failure) => failure.Kind switch
    {
        WeComLiveFailureKind.RateLimited => _localizer["WeComLive:RateLimited"],
        WeComLiveFailureKind.IpNotAllowed => _localizer["WeComLive:IpNotAllowed"],
        WeComLiveFailureKind.Unreachable => _localizer["WeComLive:Unreachable"],
        WeComLiveFailureKind.Unreadable => _localizer["WeComLive:Unreadable"],
        _ => _localizer["WeComLive:Failed", failure.Code]
    };

    private static WeComLiveRecordsResult Unavailable(WeComLiveUnavailableReason reason, string message, DateTime queriedAt)
        => new(reason, message, null, null, queriedAt);
}

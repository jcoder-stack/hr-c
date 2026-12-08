using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Policy;
using Microsoft.Extensions.Configuration;
using Volo.Abp.DependencyInjection;

namespace JcStack.AttendanceHost.Holidays;

/// <summary>从 holiday.ailcc.com 取中国大陆（zh-CN）的国务院放假安排。
///
/// **必须合并两个端点**（2026-09-21 实测）：年度接口只给放假日、一条补班都没有；
/// ICS 有全部补班日，但只标每段假期的头一天。缺了补班日后果最重——补班日多在周末，
/// 日历里少一条，那天全公司不排班不核算，而人要来上班。
///
/// ICS 里还混着 24 节气与民俗节日（湿地日、三九天……），只认「（班）」后缀的事件；
/// 括号全角半角都要认，数据源各年写法不一（2024–2026 全角，2027 半角）。
///
/// 三类分开，不合并成「放假」一类：`wage=3` 是法定节假日本身、`wage=2` 是调休放出来的假、
/// 「（班）」是调休补回来的班。2026 实测 13 + 20 + 6。合并会丢掉「这天是法定假还是调休」，
/// 而加班倍数、假期抵扣都要用到这个区分。
///
/// 对方是业余维护的免费服务，限流按 IP 算且有永久封禁规则：只在有人点预填时取数、
/// 失败不自动重试，取到的结果由调用方落库缓存。</summary>
public class AilccStatutoryHolidayFeed : IStatutoryHolidayFeed, ITransientDependency
{
    public const string HttpClientName = "StatutoryHolidays";
    private const string DefaultBaseUrl = "https://holiday.ailcc.com/api/holiday";

    private static readonly Regex IcsEvent = new(
        @"DTSTART;VALUE=DATE:(?<date>\d{8}).*?SUMMARY:(?<name>[^\r\n]+)",
        RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex MakeupWorkdaySuffix = new(@"[（(]班[）)]$", RegexOptions.Compiled);

    private readonly IHttpClientFactory _clients;
    private readonly string _baseUrl;

    public AilccStatutoryHolidayFeed(IHttpClientFactory clients, IConfiguration configuration)
    {
        _clients = clients;
        _baseUrl = (configuration["StatutoryHolidays:BaseUrl"] ?? DefaultBaseUrl).TrimEnd('/');
    }

    public string Region => "zh-CN";

    public string Name => "ailcc";

    public async Task<IReadOnlyList<HolidayEntry>> GetAsync(int year, CancellationToken cancellationToken = default)
    {
        var client = _clients.CreateClient(HttpClientName);
        var entries = new Dictionary<DateOnly, HolidayEntry>();

        foreach (var entry in await GetDaysOffAsync(client, year, cancellationToken))
            entries[entry.Date] = entry;
        foreach (var entry in await GetMakeupWorkdaysAsync(client, year, cancellationToken))
            entries[entry.Date] = entry;

        return entries.Values.OrderBy(e => e.Date).ToList();
    }

    private async Task<IEnumerable<HolidayEntry>> GetDaysOffAsync(HttpClient client, int year, CancellationToken ct)
    {
        var json = await client.GetStringAsync($"{_baseUrl}/year/{year}", ct);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("holiday", out var holiday) || holiday.ValueKind != JsonValueKind.Object)
            return [];

        var result = new List<HolidayEntry>();
        foreach (var property in holiday.EnumerateObject())
        {
            var value = property.Value;
            if (value.ValueKind != JsonValueKind.Object) continue;
            // holiday=false 是补班日，这个端点其实一条都不给；真要靠 ICS 补齐
            if (!value.TryGetProperty("holiday", out var isOff) || isOff.ValueKind != JsonValueKind.True) continue;
            if (!value.TryGetProperty("date", out var date) || !DateOnly.TryParse(date.GetString(), out var parsed)) continue;
            if (parsed.Year != year) continue;
            var name = value.TryGetProperty("name", out var n) ? n.GetString() : null;
            // wage 是工资倍数，也是这个源里唯一能分辨「法定节假日本身」与「调休放出来的假」的信号：
            // 三倍的是法定节假日，双倍的是调休。2026 实测 13 + 20 = 33
            var statutory = value.TryGetProperty("wage", out var wage) && wage.TryGetInt32(out var times) && times >= 3;
            result.Add(new HolidayEntry(parsed, statutory ? HolidayEntryType.Public : HolidayEntryType.RestCompensation, name, HolidayEntrySource.Statutory));
        }
        return result;
    }

    private async Task<IEnumerable<HolidayEntry>> GetMakeupWorkdaysAsync(HttpClient client, int year, CancellationToken ct)
    {
        var ics = await client.GetStringAsync($"{_baseUrl}/ics", ct);
        var result = new List<HolidayEntry>();
        foreach (Match match in IcsEvent.Matches(ics))
        {
            var name = match.Groups["name"].Value.Trim();
            // 节气与民俗也在这份 ICS 里，只有补班日带「班」后缀
            if (!MakeupWorkdaySuffix.IsMatch(name)) continue;
            if (!DateOnly.TryParseExact(match.Groups["date"].Value, "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date)) continue;
            if (date.Year != year) continue;
            result.Add(new HolidayEntry(date, HolidayEntryType.WorkdayCompensation, name, HolidayEntrySource.Statutory));
        }
        return result;
    }
}

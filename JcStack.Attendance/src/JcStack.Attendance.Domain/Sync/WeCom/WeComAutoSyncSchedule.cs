using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace JcStack.Attendance.Sync;

/// <summary>自动同步的时间点：存成逗号分隔的 HH:mm，按租户时区的钟点理解。</summary>
public static class WeComAutoSyncSchedule
{
    private const string Format = "HH:mm";

    /// <summary>读设置值；认不出的片段丢掉，不让一处手误停掉其余时间点。结果去重、升序。</summary>
    public static IReadOnlyList<TimeOnly> Parse(string? raw)
        => (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => TryParse(part, out var time) ? time : (TimeOnly?)null)
            .OfType<TimeOnly>().Distinct().OrderBy(t => t).ToList();

    public static bool TryParse(string? text, out TimeOnly time)
        => TimeOnly.TryParseExact(text?.Trim(), Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    public static string Serialize(IEnumerable<TimeOnly> times)
        => string.Join(",", times.Distinct().OrderBy(t => t).Select(Text));

    public static string Text(TimeOnly time) => time.ToString(Format, CultureInfo.InvariantCulture);

    /// <summary>
    /// 周期结束后还要整周期同步的天数：最后一天的夜班次日凌晨才下班，企微日报也次日才生成，结束后头两天打卡和日报还会变。
    /// 再往后只同步假勤，打卡和日报已定，每次都整月重拉只会把同样的数据再写一遍。
    /// </summary>
    public const int FullSyncDaysAfterPeriodEnd = 2;

    /// <summary>定时同步这个周期时是否只同步假勤：周期已结束超过 <see cref="FullSyncDaysAfterPeriodEnd"/> 天。</summary>
    public static bool SyncsApprovalsOnly(DateOnly periodTo, DateOnly today) => today > periodTo.AddDays(FullSyncDaysAfterPeriodEnd);

    /// <summary>后台多久看一眼到点没有，也就是时间点最多迟到多久。</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);

    /// <summary>此刻该跑的那个时间点：已经到点的里面最晚的一个。
    /// 昨天的只在刚过去两个轮询间隔之内才算——午夜前几分钟的时间点可能落在两次轮询之间，要到过了零点才被看到；
    /// 再早的不补，所以停机跨过午夜后不会去跑昨天的。</summary>
    public static DateTime? DueSlot(IReadOnlyList<TimeOnly> times, DateTime nowLocal)
    {
        var earliestYesterday = nowLocal - PollInterval * 2;
        var due = times.Select(t => nowLocal.Date + t.ToTimeSpan())
            .Concat(times.Select(t => nowLocal.Date.AddDays(-1) + t.ToTimeSpan()).Where(slot => slot > earliestYesterday))
            .Where(slot => slot <= nowLocal).Select(slot => (DateTime?)slot).Max();
        return due;
    }

    /// <summary>同一个时间点同一个周期最多排几次（含第一次）：失败的补跑有上限，企微长时间不通时不会一直排下去。</summary>
    public const int MaxAttemptsPerSlot = 3;

    /// <summary>这个时间点要不要（再）排一次。<paramref name="attempts"/> 是这个时间点已经排过的各次。
    /// 有一次还没结束或已经成功就不排；全都失败时补跑，排满上限为止：第一次补跑在下一次轮询，再往后要等上一次失败后满一个轮询间隔，
    /// 实际隔两次轮询，给企微或网络留出恢复的时间。</summary>
    public static bool ShouldQueue(IReadOnlyCollection<(SyncRunStatus Status, DateTime? FinishedAtUtc)> attempts, DateTime nowUtc)
    {
        if (attempts.Count == 0) return true;
        if (attempts.Count >= MaxAttemptsPerSlot || attempts.Any(a => a.Status != SyncRunStatus.Failed)) return false;
        var lastFailure = attempts.Max(a => a.FinishedAtUtc);
        return lastFailure is null || nowUtc - lastFailure.Value >= PollInterval * (attempts.Count - 1);
    }
}

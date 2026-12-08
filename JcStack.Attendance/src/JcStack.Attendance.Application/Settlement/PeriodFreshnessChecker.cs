using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Import;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Settlement;

/// <summary>周期的核算结果是否还可信：工作台提示与导出文件里写的「数字是否过时」取同一份判断。</summary>
/// <param name="LastRun">与周期相交的最近一次重算；为空表示从没重算过。</param>
/// <param name="UncalculatedDays">系统核算组里排了工作日却还没有核算结果的天数。</param>
/// <param name="PunchDataEnd">已导入的打卡数据覆盖到哪一天；从没导过为空。</param>
public sealed record PeriodFreshness(RecalculationRun? LastRun, DateTime? ConfigChangedAtUtc, bool ConfigChangedSinceLastRun, bool ImportedSinceLastRun, int UncalculatedDays, DateOnly? PunchDataEnd);

public class PeriodFreshnessChecker : ITransientDependency
{
    private readonly IRecalculationRunRepository _runs;
    private readonly IConfigurationChangeTracker _configChanges;
    private readonly IImportBatchRepository _batches;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IEmployeeDayScheduleRepository _schedules;

    public PeriodFreshnessChecker(IRecalculationRunRepository runs, IConfigurationChangeTracker configChanges, IImportBatchRepository batches, IAttendanceGroupRepository groups, IEmployeeDayScheduleRepository schedules)
    {
        _runs = runs; _configChanges = configChanges; _batches = batches; _groups = groups; _schedules = schedules;
    }

    public virtual async Task<PeriodFreshness> CheckAsync(AttendancePeriod period)
    {
        var lastRun = await _runs.GetLatestOverlappingAsync(period.DateFrom, period.DateTo, includeEmployeeSync: false);
        // 运行中的 Run 还没有完成时间，用开始时间兜底：期间改的配置本来就没进这次核算
        var runAt = lastRun == null ? (DateTime?)null : lastRun.CompletedAtUtc ?? lastRun.StartedAtUtc;
        var configChangedAt = await _configChanges.GetLastChangedAtAsync();
        var importChangedAt = await _batches.GetLastChangedAtAsync(period.DateFrom, period.DateTo);
        // 人工核算组照排班但不写 AttendanceDay；未核算天数只看系统核算组，否则人工组的排班会被永远算作「未核算」。
        // 周期内任一版本是人工核算的组整组排除：按组过滤的计数分不出哪几天用的是哪一版，宁可少报未核算也不把人工的天报成漏算
        var manualGroupIds = (await _groups.GetListAsync())
            .Where(g => g.AnyVersionBetween(period.DateFrom, period.DateTo, v => v.SettlementMode == SettlementMode.Manual)).Select(g => g.Id).ToList();
        var uncalculated = await _schedules.CountWorkdaysWithoutDayAsync(period.DateFrom, period.DateTo, manualGroupIds);
        return new PeriodFreshness(lastRun, configChangedAt,
            runAt != null && configChangedAt > runAt,
            // 已封账的周期数字已定格、也重算不了；批次区间只有一段，跨过它的同步批次不能让它显示需重算
            !period.IsClosed && runAt != null && importChangedAt != null && importChangedAt > runAt,
            uncalculated, await _batches.GetPunchDataEndAsync());
    }

    /// <summary>周期汇总之后又重算过（含按人同步触发的重算）、改过配置或导入过新数据：月汇总里的数字可能过时。对账页据此提示先汇总再比。</summary>
    public virtual async Task<bool> IsSummaryOutdatedAsync(AttendancePeriod period)
    {
        var freshness = await CheckAsync(period);
        var latest = await _runs.GetLatestOverlappingAsync(period.DateFrom, period.DateTo, includeEmployeeSync: true);
        var runAt = latest?.CompletedAtUtc ?? latest?.StartedAtUtc;
        if (freshness.ConfigChangedSinceLastRun || freshness.ImportedSinceLastRun || (runAt != null && runAt > period.SummarizedAtUtc)) return true;
        // 文员加班行与打卡一致的天直接计入加班：文员表在汇总之后导入或回滚过，汇总里的加班就可能过时，重新汇总即可，不用重算
        var sheetChangedAt = await _batches.GetLastFrontlineSheetChangedAtAsync(period.DateFrom, period.DateTo);
        return sheetChangedAt != null && sheetChangedAt > period.SummarizedAtUtc;
    }
}

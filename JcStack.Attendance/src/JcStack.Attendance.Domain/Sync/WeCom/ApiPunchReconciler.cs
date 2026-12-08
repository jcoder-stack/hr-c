using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Timing;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Sync;

public class ApiPunchReconciler : DomainService
{
    private readonly IPunchRecordRepository _punches;
    private readonly ICorrectionRepository _corrections;
    private readonly IClosedPeriodGuard _closedPeriods;

    public ApiPunchReconciler(IPunchRecordRepository punches, ICorrectionRepository corrections, IClosedPeriodGuard closedPeriods)
    {
        _punches = punches; _corrections = corrections; _closedPeriods = closedPeriods;
    }

    /// <summary>把接口写入的卡对齐到这次的接口结果，移除多出来的。</summary>
    /// <param name="fromUtc">接口查询窗口起点。库里的卡截到分钟，起止都收窄到整分钟，才不会把窗口外、接口没查的卡当成已删除。</param>
    public virtual async Task<ApiPunchReconciliation> ReconcileAsync(IReadOnlyCollection<Guid> employeeIds, IReadOnlySet<(Guid EmployeeId, DateTime PunchUtc)> fromApi,
        IReadOnlySet<Guid> employeesWithReports, DateTime fromUtc, DateTime toUtc, IReadOnlySet<DateOnly> observedDays, TimeZoneInfo tz)
    {
        var stored = await _punches.GetApiSyncedAsync(employeeIds, CeilingMinute(fromUtc), FloorMinute(toUtc));
        if (stored.Count == 0) return new ApiPunchReconciliation(Array.Empty<ApiSyncedPunch>(), Array.Empty<Guid>());

        var dates = stored.Select(p => LocalTime.ToLocalDate(p.PunchTimeUtc, tz)).ToList();
        var (from, to) = (dates.Min().AddDays(-1), dates.Max());
        var voids = (await _corrections.GetCalculationEffectsAsync(stored.Select(p => p.EmployeeId).Distinct().ToList(), from, to))
            .Select(c => c.ReadPayload()).OfType<VoidPunchPayload>().ToList();
        var plan = ApiPunchReconciliation.Plan(stored, fromApi, employeesWithReports,
            voids.Select(v => v.PunchId).ToHashSet(),
            voids.Select(v => v.ExternalRecordId).OfType<string>().ToHashSet(StringComparer.Ordinal),
            await _closedPeriods.GetClosedRangesAsync(from, to), observedDays, tz);

        await _punches.DeleteByIdsAsync(plan.Removable.Select(p => p.Id).ToList());
        return plan;
    }

    private static DateTime FloorMinute(DateTime t) => new(t.Ticks - t.Ticks % TimeSpan.TicksPerMinute, t.Kind);

    private static DateTime CeilingMinute(DateTime t) => t.Ticks % TimeSpan.TicksPerMinute == 0 ? t : FloorMinute(t).AddMinutes(1);
}

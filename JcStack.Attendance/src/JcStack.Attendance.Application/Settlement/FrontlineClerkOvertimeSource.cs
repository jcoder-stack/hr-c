using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Settlement;

/// <summary>从各期导入的一线文员表折出逐日加班分钟。同一个工作单元里同一期只认一次人：逐人汇总时每人都会来取。</summary>
[ExposeServices(typeof(IClerkOvertimeSource))]
public class FrontlineClerkOvertimeSource : IClerkOvertimeSource, ITransientDependency
{
    private readonly IAttendancePeriodRepository _periods;
    private readonly ReconcileSnapshotStore _store;
    private readonly FrontlineSystemDays _systemDays;
    private readonly IUnitOfWorkManager _unitOfWork;

    public FrontlineClerkOvertimeSource(IAttendancePeriodRepository periods, ReconcileSnapshotStore store, FrontlineSystemDays systemDays, IUnitOfWorkManager unitOfWork)
    {
        _periods = periods; _store = store; _systemDays = systemDays; _unitOfWork = unitOfWork;
    }

    public virtual async Task<IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), int>> GetMinutesAsync(IReadOnlyCollection<Guid>? employeeIds, DateOnly from, DateOnly to)
    {
        var minutes = new Dictionary<(Guid EmployeeId, DateOnly Date), int>();
        var wanted = employeeIds?.ToHashSet();
        foreach (var period in await _periods.GetListAsync(from, to))
        {
            var (summaries, matched) = await MatchAsync(period);
            matched = matched.Where(m => wanted == null || wanted.Contains(m.Employee.Id)).ToList();
            if (matched.Count == 0) continue;
            var (start, end) = (period.DateFrom > from ? period.DateFrom : from, period.DateTo < to ? period.DateTo : to);
            var (_, ours) = await _systemDays.LoadAsync(matched.Select(m => m.Employee.Id).Distinct().ToList(), start, end);
            foreach (var (key, value) in FrontlineSystemDays.ClerkMinutes(matched, summaries, ours))
                if (key.Date >= start && key.Date <= end) minutes[key] = value;
        }
        return minutes;
    }

    private async Task<(Dictionary<Guid, EmployeePeriodSummary> Summaries, List<FrontlineMatch> Matched)> MatchAsync(AttendancePeriod period)
    {
        var items = _unitOfWork.Current?.Items;
        var key = $"FrontlineClerkMatches:{period.Id}";
        if (items?.TryGetValue(key, out var cached) == true) return ((Dictionary<Guid, EmployeePeriodSummary>, List<FrontlineMatch>))cached;
        var files = await _store.GetFrontlineFilesAsync(period.Code);
        var (summaries, matched, _) = files.Count == 0
            ? (new Dictionary<Guid, EmployeePeriodSummary>(), new List<FrontlineMatch>(), new List<FrontlineUnmatched>())
            : await _systemDays.MatchAsync(period, FrontlineSystemDays.UsedPeople(files, period));
        if (items != null) items[key] = (summaries, matched);
        return (summaries, matched);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Schedule;

/// <summary>为按打卡匹配班次加载每人的卡与单据。取数口径与核算（<see cref="AttendanceDayManager"/>）一致：
/// 核算剔掉的卡这里也剔掉，否则一张作废或超期的卡会先定下班次，核算再当它不存在。</summary>
public class ShiftMatchEvidenceLoader : DomainService
{
    private readonly IPunchRecordRepository _punches;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly IMakeupRequestRepository _makeups;
    private readonly ICorrectionRepository _corrections;
    private readonly CorrectionEffectResolver _effects;
    private readonly MakeupCutoffCalendar _cutoffs;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public ShiftMatchEvidenceLoader(IPunchRecordRepository punches, ILeaveRequestRepository leaves, IOutingRequestRepository outings,
        IBusinessTripRequestRepository trips, IMakeupRequestRepository makeups, ICorrectionRepository corrections, CorrectionEffectResolver effects,
        MakeupCutoffCalendar cutoffs, ITenantTimeZoneProvider tenantTimeZone)
    {
        _punches = punches; _leaves = leaves; _outings = outings; _trips = trips; _makeups = makeups;
        _corrections = corrections; _effects = effects; _cutoffs = cutoffs; _tenantTimeZone = tenantTimeZone;
    }

    /// <summary>区间两端各多取一天：解析排班时首末日各带一个邻日；邻日的晚班时段伸到再次日凌晨，那里的上班卡还要找它不满 24 小时的下班卡判配没配上对，卡多取到 <paramref name="to"/> 后第四天的零点。
    /// 证据只读，全部不跟踪：整月全员重排时这些行若进了跟踪器，后续每次变更检测都要扫一遍。</summary>
    public virtual async Task<IReadOnlyDictionary<Guid, MatchEvidence>> LoadAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (employeeIds.Count == 0) return new Dictionary<Guid, MatchEvidence>();
        using (_punches.DisableTracking())
        using (_leaves.DisableTracking())
        using (_outings.DisableTracking())
        using (_trips.DisableTracking())
        using (_makeups.DisableTracking())
        using (_corrections.DisableTracking())
            return await LoadUntrackedAsync(employeeIds, from, to, null, ct);
    }

    /// <summary>纠正预览用：把还没落库的草稿（新补的卡与单据、作废、或要撤销的那条纠正）并进这名员工的证据，取数口径与 <see cref="LoadAsync(IReadOnlyCollection{Guid}, DateOnly, DateOnly, CancellationToken)"/> 相同。</summary>
    public virtual async Task<MatchEvidence> LoadAsync(MatchEvidenceDraft draft, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        using (_punches.DisableTracking())
        using (_leaves.DisableTracking())
        using (_outings.DisableTracking())
        using (_trips.DisableTracking())
        using (_makeups.DisableTracking())
        using (_corrections.DisableTracking())
            return (await LoadUntrackedAsync(new[] { draft.EmployeeId }, from, to, draft, ct))[draft.EmployeeId];
    }

    private async Task<IReadOnlyDictionary<Guid, MatchEvidence>> LoadUntrackedAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, MatchEvidenceDraft? draft, CancellationToken ct)
    {
        var result = new Dictionary<Guid, MatchEvidence>();

        var tz = await _tenantTimeZone.GetAsync();
        var (rangeFrom, rangeTo) = (from.AddDays(-1), to.AddDays(1));
        var punchesByEmp = (await _punches.GetListByEmployeesAsync(employeeIds,
                LocalTime.ToUtc(rangeFrom, TimeSpan.Zero, tz), LocalTime.ToUtc(to.AddDays(4), TimeSpan.Zero, tz), ct))
            .ToLookup(p => p.EmployeeId);
        var correctionsByEmp = (await _corrections.GetCalculationEffectsAsync(employeeIds, rangeFrom, rangeTo, ct)).ToLookup(c => c.EmployeeId);
        var makeupCutoffs = await _cutoffs.BuildAsync(rangeFrom, rangeTo);
        var requestCutoffs = await _cutoffs.BuildForRequestsAsync(rangeFrom, rangeTo);

        foreach (var employeeId in employeeIds)
        {
            var d = draft?.EmployeeId == employeeId ? draft : null;
            var punches = punchesByEmp[employeeId].Where(p => p.Id != d?.RemovedPunchId).Concat(d?.AddedPunches ?? Array.Empty<PunchRecord>()).ToList();
            // 补卡审批全部状态都要：已通过的给出补卡类型，未通过的用来剔掉企微明细里没撤掉的卡
            var makeups = await _makeups.GetListAsync(employeeId, rangeFrom, rangeTo, null, cancellationToken: ct);
            var sides = makeups.Where(m => m.CreatedPunchRecordId.HasValue && m.PunchType.HasValue)
                .GroupBy(m => m.CreatedPunchRecordId!.Value).ToDictionary(g => g.Key, g => g.First().PunchType!.Value);
            var expired = makeupCutoffs.IsEnabled
                ? ExpiredMakeupFilter.Resolve(makeups.Where(m => m.Status == ImportedRequestStatus.Approved).ToList(), punches, makeupCutoffs.CutoffUtcFor)
                : new HashSet<Guid>();
            var effects = await _effects.ResolveAsync(employeeId, correctionsByEmp[employeeId].Where(c => c.Id != d?.ExcludedCorrectionId).ToList());
            foreach (var (punchId, side) in effects.PunchSides) sides[punchId] = side;
            var voided = effects.VoidedPunchIds;
            if (d != null)
            {
                foreach (var (punchId, side) in d.AddedSides) sides[punchId] = side;
                voided = voided.Concat(d.VoidedPunchIds).ToHashSet();
            }

            var dropped = new Dictionary<Guid, IReadOnlySet<DateOnly>>();
            result[employeeId] = MatchEvidence.From(punches, sides,
                PunchPairingFacts.Dropper(voided, expired, MakeupMinutes.From(makeups)),
                Kept(WithDraft(await _leaves.GetListAsync(employeeId, rangeFrom, rangeTo, ImportedRequestStatus.Approved, cancellationToken: ct), d), requestCutoffs, rangeFrom, rangeTo, dropped),
                Kept(WithDraft(await _outings.GetListAsync(employeeId, rangeFrom, rangeTo, ImportedRequestStatus.Approved, cancellationToken: ct), d), requestCutoffs, rangeFrom, rangeTo, dropped),
                Kept(WithDraft(await _trips.GetListAsync(employeeId, rangeFrom, rangeTo, ImportedRequestStatus.Approved, cancellationToken: ct), d), requestCutoffs, rangeFrom, rangeTo, dropped),
                tz, dropped);
        }
        return result;
    }

    /// <summary>核算按天剔除截止外的单据，匹配按同样的天数口径：区间内整张都被剔的单据丢掉，部分被剔的记下被剔的日子写进 <paramref name="dropped"/>。</summary>
    private static List<T> Kept<T>(List<T> requests, MakeupCutoffLookup cutoffs, DateOnly rangeFrom, DateOnly rangeTo, Dictionary<Guid, IReadOnlySet<DateOnly>> dropped)
        where T : ImportedRequestBase
    {
        if (!cutoffs.IsEnabled) return requests;
        var kept = new List<T>();
        foreach (var r in requests)
        {
            var (dateFrom, dateTo) = Dates(r);
            var (first, last) = (dateFrom > rangeFrom ? dateFrom : rangeFrom, dateTo < rangeTo ? dateTo : rangeTo);
            var cut = new HashSet<DateOnly>();
            for (var d = first; d <= last; d = d.AddDays(1))
                if (ExpiredRequestFilter.Split(new[] { r }, d, cutoffs.CutoffUtcFor).Kept.Count == 0) cut.Add(d);
            if (first > last || cut.Count == last.DayNumber - first.DayNumber + 1) continue;
            if (cut.Count > 0) dropped[r.Id] = cut;
            kept.Add(r);
        }
        return kept;
    }

    private static List<T> WithDraft<T>(List<T> requests, MatchEvidenceDraft? draft) where T : ImportedRequestBase
        => draft == null ? requests : requests.Where(r => r.Id != draft.RemovedRequestId).Concat(draft.AddedRequests.OfType<T>()).ToList();

    private static (DateOnly From, DateOnly To) Dates(ImportedRequestBase r) => r switch
    {
        LeaveRequest l => (l.DateFrom, l.DateTo),
        OutingRequest o => (o.DateFrom, o.DateTo),
        BusinessTripRequest t => (t.DateFrom, t.DateTo),
        _ => throw new ArgumentOutOfRangeException(nameof(r), r.GetType().Name)
    };
}

/// <summary>纠正预览要并进匹配证据的草稿：新补的卡及其上 / 下班、新补的单据、新作废的卡；撤销预览则给出要剔掉的那条纠正与它派生的卡和单据。</summary>
public sealed record MatchEvidenceDraft(Guid EmployeeId)
{
    public IReadOnlyList<PunchRecord> AddedPunches { get; init; } = Array.Empty<PunchRecord>();
    public IReadOnlyDictionary<Guid, PunchType> AddedSides { get; init; } = new Dictionary<Guid, PunchType>();
    public IReadOnlyList<ImportedRequestBase> AddedRequests { get; init; } = Array.Empty<ImportedRequestBase>();
    public IReadOnlySet<Guid> VoidedPunchIds { get; init; } = new HashSet<Guid>();
    public Guid? ExcludedCorrectionId { get; init; }
    public Guid? RemovedPunchId { get; init; }
    public Guid? RemovedRequestId { get; init; }
}

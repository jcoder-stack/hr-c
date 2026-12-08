using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Import;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.Logging;
using Volo.Abp.Domain.Services;
using Volo.Abp.Settings;
using Volo.Abp;

namespace JcStack.Attendance.Calculation;

public class AttendanceDayManager : DomainService
{
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IPunchRecordRepository _punches;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly IMakeupRequestRepository _makeups;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IShiftRepository _shifts;
    private readonly IRequestPolicyRepository _policies;
    private readonly IAttendanceDayRepository _days;
    private readonly ISettingProvider _settings;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IClosedPeriodGuard _closed;
    private readonly MakeupCutoffCalendar _cutoffs;
    private readonly ICorrectionRepository _corrections;
    private readonly CorrectionEffectResolver _effects;
    private readonly IImportBatchRepository _batches;
    private readonly IEmployeeRepository _employees;
    private readonly CorrectionManager _correctionManager;

    public AttendanceDayManager(IEmployeeDayScheduleRepository schedules, IPunchRecordRepository punches, ILeaveRequestRepository leaves, IOutingRequestRepository outings,
        IBusinessTripRequestRepository trips, IMakeupRequestRepository makeups, IAttendanceGroupRepository groups, IShiftRepository shifts, IRequestPolicyRepository policies, IAttendanceDayRepository days,
        ISettingProvider settings, ITenantTimeZoneProvider tenantTimeZone, IClosedPeriodGuard closed, MakeupCutoffCalendar cutoffs,
        ICorrectionRepository corrections, CorrectionEffectResolver effects, IImportBatchRepository batches, IEmployeeRepository employees, CorrectionManager correctionManager)
    {
        _schedules = schedules; _punches = punches; _leaves = leaves; _outings = outings; _trips = trips; _makeups = makeups; _groups = groups; _shifts = shifts; _policies = policies; _days = days;
        _settings = settings; _tenantTimeZone = tenantTimeZone; _closed = closed; _cutoffs = cutoffs;
        _corrections = corrections; _effects = effects; _batches = batches; _employees = employees; _correctionManager = correctionManager;
    }

    public virtual async Task<EmployeeCalculationResult> CalculateEmployeeAsync(Guid employeeId, DateOnly from, DateOnly to, Guid? runId)
    {
        var totalDays = to.DayNumber - from.DayNumber + 1;
        var schedules = (await _schedules.GetListAsync(employeeId, from, to)).OrderBy(s => s.Date).ToList();
        var failed = new List<FailedDay>();
        int succeeded = 0, changed = 0, skipped = totalDays - schedules.Count;

        // 排班行没了（补了入职日期、分配被缩短、组停用）日结果不会跟着消失，异常页与月报会一直看见这些「幽灵」天；
        // 封账日除外，封账后的结果已定格
        var existing = await _days.GetListAsync(employeeId, from, to);
        var closed = await _closed.GetClosedRangesAsync(from, to);
        var scheduledDates = schedules.Select(s => s.Date).ToHashSet();
        foreach (var orphan in existing.Where(d => !scheduledDates.Contains(d.Date) && !closed.Covers(d.Date)).ToList())
        {
            await _days.DeleteAsync(orphan);
            existing.Remove(orphan);
        }
        if (schedules.Count == 0) return new EmployeeCalculationResult(0, 0, skipped, 0, failed);

        var ctx = await LoadContextAsync(employeeId, schedules, from, to);
        ctx.Closed = closed;
        ctx.Existing = existing.ToDictionary(d => d.Date);
        var confirmations = (await _corrections.GetActiveConfirmationsAsync(employeeId, from, to)).ToLookup(c => c.DateFrom);
        var now = Clock.Now;
        var ownEnds = await _batches.GetEmployeePunchDataEndsAsync(new[] { employeeId });
        var punchDataEnd = PunchDataEnd.Effective(await _batches.GetPunchDataEndAsync(), ownEnds.TryGetValue(employeeId, out var ownEnd) ? ownEnd : null);
        foreach (var schedule in schedules)
        {
            // 封账周期内的日结果已定格，不再重算
            if (ctx.Closed.Covers(schedule.Date)) { skipped++; continue; }
            // 打卡数据只导到这天为止：之后的日子没有打卡可比，判出来只会是整天旷工，留作未核算，已有的旧结果清掉
            if (punchDataEnd is { } end && schedule.Date > end)
            {
                if (ctx.Existing.TryGetValue(schedule.Date, out var beyond)) await _days.DeleteAsync(beyond);
                skipped++;
                continue;
            }
            // 窗口未结束的日不核算，等下次重算
            if (schedule.WindowEndUtc > now) { skipped++; continue; }
            // 人工核算的组只排班不核算：不写日结果；组从系统改成人工后重算要把旧行清掉，否则异常侧与月报还看得见它。全勤推定照常核算，分支在核算器里
            if (GroupOn(schedule, ctx) is { SettlementMode: SettlementMode.Manual })
            {
                if (ctx.Existing.TryGetValue(schedule.Date, out var stale)) await _days.DeleteAsync(stale);
                skipped++;
                continue;
            }
            try
            {
                var result = AttendanceCalculator.Calculate(BuildInput(schedule, ctx));
                var correctionId = result.RawFigures == null ? null : (ctx.Effects.ClerkDayFor(schedule.Date)?.CorrectionId ?? ctx.Effects.ExcusalFor(schedule.Date)?.CorrectionId);
                var day = ctx.Existing.GetValueOrDefault(schedule.Date);
                if (day == null)
                {
                    day = new AttendanceDay(GuidGenerator.Create(), CurrentTenant.Id, employeeId, schedule.Date);
                    day.Apply(result, schedule.Version, schedule.Kind, schedule.AttendanceGroupId, schedule.ShiftId, correctionId, runId, now, CountMakeups(schedule, ctx));
                    await _days.InsertAsync(day);
                    changed++;
                }
                else
                {
                    if (day.Apply(result, schedule.Version, schedule.Kind, schedule.AttendanceGroupId, schedule.ShiftId, correctionId, runId, now, CountMakeups(schedule, ctx))) changed++;
                    await _days.UpdateAsync(day);
                }
                succeeded++;
                foreach (var confirmation in confirmations[schedule.Date]) await RevokeStaleConfirmationAsync(confirmation, result.Figures);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Attendance calculation failed for employee {EmployeeId} on {Date}", employeeId, schedule.Date);
                failed.Add(new FailedDay(employeeId, schedule.Date, (ex as BusinessException)?.Code ?? ex.GetType().Name, ex.Message));
            }
        }
        return new EmployeeCalculationResult(succeeded, failed.Count, skipped, changed, failed);
    }

    /// <summary>按当前数据重算（不落库）这些天核算采用的班次时段，弹性班已按到岗顺延；解释核算依据用。算不出来的天不在结果里。</summary>
    public virtual async Task<Dictionary<DateOnly, UtcInterval>> GetShiftSpansAsync(Guid employeeId, IReadOnlyCollection<DateOnly> dates)
    {
        var result = new Dictionary<DateOnly, UtcInterval>();
        if (dates.Count == 0) return result;
        var schedules = (await _schedules.GetListAsync(employeeId, dates.Min(), dates.Max())).Where(s => dates.Contains(s.Date)).OrderBy(s => s.Date).ToList();
        if (schedules.Count == 0) return result;
        var ctx = await LoadContextAsync(employeeId, schedules, dates.Min(), dates.Max());
        foreach (var schedule in schedules)
        {
            try
            {
                if (AttendanceCalculator.Calculate(BuildInput(schedule, ctx)).Shift is { } shift) result[schedule.Date] = shift;
            }
            catch (BusinessException)
            {
                // 班次被删等核算本身就会失败的天，依据里不写班次即可
            }
        }
        return result;
    }

    /// <summary>确认只对复核时的那份判定有效；重算后判定变了，HR 看过的就不是现在的结果，由系统撤销让这天回到未复核。</summary>
    private async Task RevokeStaleConfirmationAsync(AttendanceCorrection confirmation, DayFigures figures)
    {
        var payload = (ConfirmPayload)confirmation.ReadPayload();
        if (payload.Matches(figures)) return;
        var was = ConfirmPayload.Describe(payload.Flags, payload.LateMinutes, payload.EarlyLeaveMinutes, payload.AbsentMinutes);
        var now = ConfirmPayload.Describe(figures.IssueFlags, figures.LateMinutes, figures.EarlyLeaveMinutes, figures.AbsentMinutes);
        await _correctionManager.RevokeBySystemAsync(confirmation, $"判定已变化（确认时：{was}；现在：{now}），确认失效");
    }

    /// <summary>干跑一条纠正草稿：逐日跑两遍同一个纯函数，一遍不带草稿一遍带，不落库、不入队。
    /// 补卡、作废、补单会改按打卡匹配的证据，提交后的重算会先重新匹配班次，干跑的「之后」同样先按草稿重新匹配。</summary>
    public virtual async Task<List<CorrectionPreviewDay>> PreviewCorrectionAsync(CorrectionDraft draft)
    {
        var schedules = (await _schedules.GetListAsync(draft.EmployeeId, draft.DateFrom, draft.DateTo)).OrderBy(s => s.Date).ToList();
        if (schedules.Count == 0) return new List<CorrectionPreviewDay>();

        var artifacts = BuildDraftArtifacts(draft);
        var rematched = await RematchAsync(schedules, artifacts.Evidence, draft.DateFrom, draft.DateTo);
        var ctx = await LoadContextAsync(draft.EmployeeId, schedules.Concat(rematched).ToList(), draft.DateFrom, draft.DateTo);
        var previews = new List<CorrectionPreviewDay>();
        for (var i = 0; i < schedules.Count; i++)
        {
            var before = AttendanceCalculator.Calculate(BuildInput(schedules[i], ctx));
            var after = AttendanceCalculator.Calculate(ApplyDraft(BuildInput(rematched[i], ctx), draft, artifacts));
            previews.Add(new CorrectionPreviewDay(schedules[i].Date, before.Figures, after.Figures));
        }
        return previews;
    }

    /// <summary>干跑给这个人这些天各加一条豁免：与 <see cref="PreviewCorrectionAsync"/> 同一个核算与同一套草稿套用，只是整段只载入一次上下文，批量导出逐天给「豁免后」的数字用。
    /// 不落库、不入队；算不出来的天不在结果里。</summary>
    public virtual async Task<Dictionary<DateOnly, DayFigures>> PreviewExcusalsAsync(Guid employeeId, IReadOnlyCollection<DateOnly> dates, AttendanceIssueFlags flags)
    {
        var result = new Dictionary<DateOnly, DayFigures>();
        if (dates.Count == 0) return result;
        var from = dates.Min();
        var to = dates.Max();
        var schedules = (await _schedules.GetListAsync(employeeId, from, to)).Where(s => dates.Contains(s.Date)).OrderBy(s => s.Date).ToList();
        if (schedules.Count == 0) return result;
        var ctx = await LoadContextAsync(employeeId, schedules, from, to);
        var none = new DraftArtifacts(null, null, null, null);
        foreach (var schedule in schedules)
        {
            try
            {
                var draft = new CorrectionDraft(employeeId, schedule.Date, schedule.Date, new ExcuseDayPayload(flags), string.Empty);
                result[schedule.Date] = AttendanceCalculator.Calculate(ApplyDraft(BuildInput(schedule, ctx), draft, none)).Figures;
            }
            catch (BusinessException ex)
            {
                Logger.LogWarning(ex, "Excusal preview failed for employee {EmployeeId} on {Date}", employeeId, schedule.Date);
            }
        }
        return result;
    }

    /// <summary>干跑作废一条生效中的纠正：before 是现状（含它的派生效果），after 是把它的效果从核算输入里剔掉、并按剔掉后的证据重新匹配班次再算，不落库、不入队。</summary>
    public virtual async Task<List<CorrectionPreviewDay>> PreviewRevokeAsync(AttendanceCorrection correction)
    {
        var schedules = (await _schedules.GetListAsync(correction.EmployeeId, correction.DateFrom, correction.DateTo)).OrderBy(s => s.Date).ToList();
        if (schedules.Count == 0) return new List<CorrectionPreviewDay>();

        var evidence = correction.Kind is CorrectionKind.AddPunch or CorrectionKind.VoidPunch or CorrectionKind.AddRequest
            ? new MatchEvidenceDraft(correction.EmployeeId) { ExcludedCorrectionId = correction.Id, RemovedPunchId = correction.DerivedPunchId, RemovedRequestId = correction.DerivedRequestId }
            : null;
        var rematched = await RematchAsync(schedules, evidence, correction.DateFrom, correction.DateTo);
        var ctx = await LoadContextAsync(correction.EmployeeId, schedules.Concat(rematched).ToList(), correction.DateFrom, correction.DateTo);
        // 作废打卡与豁免会和别的纠正叠在同一张卡、同一天上，只能去掉这一条后重新合成，不能从合成结果里减
        var remaining = correction.Kind is CorrectionKind.VoidPunch or CorrectionKind.ExcuseDay or CorrectionKind.ConfirmSchedule or CorrectionKind.LeaveDuration or CorrectionKind.ClerkDay
            ? await _effects.ResolveAsync(correction.EmployeeId,
                (await _corrections.GetCalculationEffectsAsync(new[] { correction.EmployeeId }, correction.DateFrom, correction.DateTo)).Where(c => c.Id != correction.Id).ToList())
            : ctx.Effects;
        var previews = new List<CorrectionPreviewDay>();
        for (var i = 0; i < schedules.Count; i++)
        {
            var before = AttendanceCalculator.Calculate(BuildInput(schedules[i], ctx));
            var after = AttendanceCalculator.Calculate(RemoveCorrection(BuildInput(rematched[i], ctx), correction, remaining));
            previews.Add(new CorrectionPreviewDay(schedules[i].Date, before.Figures, after.Figures));
        }
        return previews;
    }

    /// <summary>按草稿重新匹配后的逐日排班，与 <paramref name="schedules"/> 一一对应；没变的天原样返回现有行，变了的天给一行不落库的临时行。
    /// 只有现有行本就由匹配决定（含挂起）时才重解析：不匹配的组证据改了也不影响排班，免得为每次预览重载全部组与日历。</summary>
    private async Task<List<EmployeeDaySchedule>> RematchAsync(List<EmployeeDaySchedule> schedules, MatchEvidenceDraft? evidence, DateOnly from, DateOnly to)
    {
        if (evidence == null || !schedules.Any(s => s.DecidedBy is ScheduleDecidedBy.MatchedByPunch or ScheduleDecidedBy.MatchedByRequest or ScheduleDecidedBy.MatchPending or ScheduleDecidedBy.MatchedByDefault))
            return schedules;
        var decisions = await LazyServiceProvider.LazyGetRequiredService<ScheduleManager>().PreviewWithDraftAsync(evidence, from, to);
        return schedules.Select(s => decisions.TryGetValue(s.Date, out var d) && s.DiffAgainst(d) != null
            ? new EmployeeDaySchedule(GuidGenerator.Create(), s.TenantId, s.EmployeeId, s.Date, d)
            : s).ToList();
    }

    /// <summary>草稿派生的卡与单据只建一次：核算输入与匹配证据必须是同一张卡、同一张单。</summary>
    private sealed record DraftArtifacts(PunchRecord? Punch, PunchType? Side, ImportedRequestBase? Request, MatchEvidenceDraft? Evidence);

    private DraftArtifacts BuildDraftArtifacts(CorrectionDraft draft)
    {
        switch (draft.Payload)
        {
            case AddPunchPayload p:
            {
                var punch = CorrectionDerivation.BuildPunch(GuidGenerator.Create(), CurrentTenant.Id, draft.EmployeeId, p, CorrectionDerivation.ExternalRecordId(GuidGenerator.Create()), null);
                var sides = p.Side is { } side ? new Dictionary<Guid, PunchType> { [punch.Id] = side } : new Dictionary<Guid, PunchType>();
                return new DraftArtifacts(punch, p.Side, null, new MatchEvidenceDraft(draft.EmployeeId) { AddedPunches = new[] { punch }, AddedSides = sides });
            }
            case VoidPunchPayload p:
                return new DraftArtifacts(null, null, null, new MatchEvidenceDraft(draft.EmployeeId) { VoidedPunchIds = new HashSet<Guid> { p.PunchId } });
            case AddRequestPayload p:
            {
                var request = CorrectionDerivation.BuildRequest(GuidGenerator.Create(), CurrentTenant.Id, draft.EmployeeId, p, CorrectionDerivation.ExternalRecordId(GuidGenerator.Create()));
                return new DraftArtifacts(null, null, request, new MatchEvidenceDraft(draft.EmployeeId) { AddedRequests = new[] { request } });
            }
            default:
                return new DraftArtifacts(null, null, null, null);
        }
    }

    /// <summary>与 <see cref="ApplyDraft"/> 对称：派生的卡与假勤单按 Id 剔掉，作废标记与豁免换成其余生效纠正合成的结果。</summary>
    private static CalculationInput RemoveCorrection(CalculationInput input, AttendanceCorrection correction, CorrectionEffects remaining)
    {
        var punchId = correction.DerivedPunchId;
        var requestId = correction.DerivedRequestId;
        return input with
        {
            Punches = punchId == null ? input.Punches : input.Punches.Where(p => p.Id != punchId).ToList(),
            Leaves = requestId == null ? input.Leaves : input.Leaves.Where(r => r.Id != requestId).ToList(),
            Outings = requestId == null ? input.Outings : input.Outings.Where(r => r.Id != requestId).ToList(),
            Trips = requestId == null ? input.Trips : input.Trips.Where(r => r.Id != requestId).ToList(),
            VoidedPunchIds = remaining.VoidedPunchIds.Count > 0 ? remaining.VoidedPunchIds : null,
            Excusal = remaining.ExcusalFor(input.Schedule.Date)?.Flags,
            ScheduleConfirmed = remaining.IsScheduleConfirmed(input.Schedule.Date, input.Schedule.ShiftId),
            StatedChosenLeaveIds = remaining.StatedChosenLeaveIds(input.Leaves),
            ClerkOverride = remaining.ClerkDayFor(input.Schedule.Date)
        };
    }

    private static CalculationInput ApplyDraft(CalculationInput input, CorrectionDraft draft, DraftArtifacts artifacts)
    {
        var date = input.Schedule.Date;
        switch (draft.Payload)
        {
            case AddPunchPayload when artifacts.Punch is { } punch:
            {
                // HR 补卡选的上 / 下班与提交后核算同样并进补卡类型，判班次与打卡不符要用
                var sides = artifacts.Side is { } side
                    ? new Dictionary<Guid, PunchType>(input.MakeupPunchSides ?? new Dictionary<Guid, PunchType>()) { [punch.Id] = side }
                    : input.MakeupPunchSides;
                return input with { Punches = input.Punches.Concat(new[] { punch }).ToList(), MakeupPunchSides = sides };
            }
            case VoidPunchPayload p:
            {
                var voided = new HashSet<Guid>(input.VoidedPunchIds ?? (IReadOnlySet<Guid>)new HashSet<Guid>()) { p.PunchId };
                return input with { VoidedPunchIds = voided };
            }
            case AddRequestPayload p when p.From <= date && p.To >= date && artifacts.Request is { } request:
            {
                return request switch
                {
                    LeaveRequest l => input with { Leaves = input.Leaves.Concat(new[] { l }).ToList() },
                    OutingRequest o => input with { Outings = input.Outings.Concat(new[] { o }).ToList() },
                    BusinessTripRequest t => input with { Trips = input.Trips.Concat(new[] { t }).ToList() },
                    _ => input
                };
            }
            case ExcuseDayPayload p when draft.DateFrom <= date && draft.DateTo >= date:
                return input with { Excusal = (input.Excusal ?? AttendanceIssueFlags.None) | p.ExcusedFlags };
            case ConfirmSchedulePayload p when draft.DateFrom <= date && draft.DateTo >= date && p.ShiftId == input.Schedule.ShiftId:
                return input with { ScheduleConfirmed = true };
            case LeaveDurationPayload p:
            {
                var chosen = new HashSet<Guid>(input.StatedChosenLeaveIds ?? (IReadOnlySet<Guid>)new HashSet<Guid>());
                foreach (var l in input.Leaves.Where(l => l.ExternalRecordId == p.ExternalRecordId))
                    if (p.Side == LeaveDurationSide.Stated && p.Matches(l)) chosen.Add(l.Id); else chosen.Remove(l.Id);
                return input with { StatedChosenLeaveIds = chosen.Count > 0 ? chosen : null };
            }
            case ClerkDayPayload p when draft.DateFrom <= date && draft.DateTo >= date:
                return input with { ClerkOverride = new ClerkDayOverride(p.Hours, p.Marks, p.Overtime, Guid.Empty, p.AdoptOvertime, p.KeepSystemLeaveType) };
            default:
                return input;
        }
    }

    // 口径只有 SettingDefinition 一个来源；这里不回落任何值，取不到就是宿主没注册设置定义
    private async Task<string> GetRequiredSettingAsync(string name)
        => await _settings.GetOrNullAsync(name) ?? throw new AbpException($"Setting '{name}' is not defined.");

    protected sealed class Context
    {
        public Dictionary<Guid, AttendanceGroup> Groups = new();
        public Dictionary<Guid, Shift> Shifts = new();
        public List<PunchRecord> Punches = new();
        public List<LeaveRequest> Leaves = new();
        public List<OutingRequest> Outings = new();
        public List<BusinessTripRequest> Trips = new();
        public IReadOnlyDictionary<LeaveType, LeaveRule> LeaveRules = new Dictionary<LeaveType, LeaveRule>();
        public DurationPolicy? OutingPolicy;
        public DurationPolicy? TripPolicy;
        public TimeSpan HalfDaySplitTime;
        public bool HalfDayByWorkMinutes;
        public bool MultiSegmentWorkByOuterPunches;
        public bool SegmentWorkByOnePunch;
        public bool DeductRaisedLeaveFromWork;
        public int StandardWorkdayMinutes;
        public TimeZoneInfo TimeZone = null!;
        public Dictionary<DateOnly, AttendanceDay> Existing = new();
        public IReadOnlyList<ClosedRange> Closed = Array.Empty<ClosedRange>();
        public IReadOnlySet<Guid> ExpiredMakeupPunchIds = new HashSet<Guid>();
        public MakeupMinutes MakeupMinutes = MakeupMinutes.None;
        public Func<DateOnly, DateTime?>? RequestCutoffUtcFor;
        public CorrectionEffects Effects = CorrectionEffects.None;
        /// <summary>该员工已通过的企微补卡，按补卡日期分组计数。</summary>
        public Dictionary<DateOnly, int> ApprovedMakeupsByDate = new();
        /// <summary>入职当天豁免开启时，该员工的入职日与返聘日；关闭时为空集，BuildInput 一律不豁免。</summary>
        public IReadOnlySet<DateOnly> HireDays = new HashSet<DateOnly>();
        /// <summary>离职当天豁免开启时，该员工每段任职的离职日期；关闭时为空集。</summary>
        public IReadOnlySet<DateOnly> LeaveDays = new HashSet<DateOnly>();
        /// <summary>补卡生成的卡的补卡类型：企微没给它们打卡类型，判班次与打卡不符要用。</summary>
        public Dictionary<Guid, PunchType> MakeupPunchSides = new();
        public PunchPairingFacts Pairing = PunchPairingFacts.None;
        /// <summary>开了加班统计的组，其非工作日套用的平时班次，按（考勤组，日期）索引。</summary>
        public Dictionary<(Guid GroupId, DateOnly Date), Guid> OvertimeTemplateShiftIds = new();
        /// <summary>该员工的计薪方式配了周六出勤工时记加班时为真。</summary>
        public bool SaturdayAsOvertime;
    }

    protected virtual async Task<Context> LoadContextAsync(Guid employeeId, IReadOnlyList<EmployeeDaySchedule> schedules, DateOnly from, DateOnly to)
    {
        var ctx = new Context();
        var groupIds = schedules.Where(s => s.AttendanceGroupId.HasValue).Select(s => s.AttendanceGroupId!.Value).Distinct().ToList();
        // 判游离卡要看卡对，跨零点的卡对会跨出核算范围：前后各多取一天的排班与卡，只用于配对
        var pairingSchedules = await _schedules.GetListAsync(employeeId, from.AddDays(-1), to.AddDays(1));
        var shiftIds = schedules.Concat(pairingSchedules).Where(s => s.ShiftId.HasValue).Select(s => s.ShiftId!.Value).ToHashSet();
        if (groupIds.Count > 0) ctx.Groups = (await _groups.GetListByIdsAsync(groupIds)).ToDictionary(g => g.Id);
        foreach (var s in schedules.Where(s => s.Kind != DayKind.ScheduledWorkday && s.AttendanceGroupId.HasValue))
        {
            if (GroupOn(s, ctx) is not { OvertimeEnabled: true } group) continue;
            if (group.WorkPattern.WorkdayShiftIdOn(s.Date) is not { } templateId) continue;
            ctx.OvertimeTemplateShiftIds[(group.Id, s.Date)] = templateId;
            shiftIds.Add(templateId);
        }
        if (shiftIds.Count > 0) ctx.Shifts = (await _shifts.GetListByIdsAsync(shiftIds.ToList())).ToDictionary(s => s.Id);
        ctx.Punches = await _punches.GetListAsync(employeeId, schedules.Min(s => s.WindowStartUtc), schedules.Max(s => s.WindowEndUtc));
        var pairingPunches = await _punches.GetListAsync(employeeId, schedules.Min(s => s.WindowStartUtc).AddDays(-1), schedules.Max(s => s.WindowEndUtc).AddDays(1));
        ctx.Leaves = await _leaves.GetListAsync(employeeId, from, to, ImportedRequestStatus.Approved);
        ctx.Outings = await _outings.GetListAsync(employeeId, from, to, ImportedRequestStatus.Approved);
        ctx.Trips = await _trips.GetListAsync(employeeId, from, to, ImportedRequestStatus.Approved);
        var policies = await _policies.GetListAsync();
        var durations = new RequestDurationPolicies(policies);
        ctx.LeaveRules = durations.LeaveRules;
        ctx.OutingPolicy = durations.Outing;
        ctx.TripPolicy = durations.BusinessTrip;
        ctx.HalfDaySplitTime = TimeSpan.Parse(await GetRequiredSettingAsync(AttendanceSettings.CalcHalfDaySplitTime));
        ctx.HalfDayByWorkMinutes = bool.Parse(await GetRequiredSettingAsync(AttendanceSettings.CalcHalfDayByWorkMinutes));
        ctx.MultiSegmentWorkByOuterPunches = bool.Parse(await GetRequiredSettingAsync(AttendanceSettings.CalcMultiSegmentWorkByOuterPunches));
        ctx.SegmentWorkByOnePunch = bool.Parse(await GetRequiredSettingAsync(AttendanceSettings.CalcSegmentWorkByOnePunch));
        ctx.DeductRaisedLeaveFromWork = bool.Parse(await GetRequiredSettingAsync(AttendanceSettings.CalcDeductRaisedLeaveFromWork));
        ctx.StandardWorkdayMinutes = await _settings.GetAsync<int>(AttendanceSettings.StandardWorkdayMinutes);
        ctx.TimeZone = await _tenantTimeZone.GetAsync();

        // 补卡审批全部状态都要：已通过的认补卡，未通过的用来剔掉企微明细里没撤掉的卡。补卡日期与补卡时间可能差一天（夜班次日下班卡），前后各放一天
        var makeups = await _makeups.GetListAsync(employeeId, from.AddDays(-1), to.AddDays(1), null);
        ctx.MakeupMinutes = MakeupMinutes.From(makeups);
        ctx.ApprovedMakeupsByDate = makeups.Where(m => m.Status == ImportedRequestStatus.Approved)
            .GroupBy(m => m.Date).ToDictionary(g => g.Key, g => g.Count());
        ctx.MakeupPunchSides = makeups.Where(m => m.CreatedPunchRecordId.HasValue && m.PunchType.HasValue)
            .GroupBy(m => m.CreatedPunchRecordId!.Value).ToDictionary(g => g.Key, g => g.First().PunchType!.Value);
        // 超期补卡要在配对范围里一并剔掉，否则前后一天的超期补卡仍会配成对；核算各天按窗口取卡，多出来的卡不影响它们
        var cutoffs = await _cutoffs.BuildAsync(from.AddDays(-1), to.AddDays(1));
        if (cutoffs.IsEnabled)
            ctx.ExpiredMakeupPunchIds = ExpiredMakeupFilter.Resolve(makeups.Where(m => m.Status == ImportedRequestStatus.Approved).ToList(), pairingPunches, cutoffs.CutoffUtcFor);
        var requestCutoffs = await _cutoffs.BuildForRequestsAsync(from, to);
        if (requestCutoffs.IsEnabled) ctx.RequestCutoffUtcFor = requestCutoffs.CutoffUtcFor;
        // 夜班次日凌晨的补卡，纠正日期比排班日晚一天，多取一天才找得到它派生的卡
        ctx.Effects = await _effects.ResolveAsync(employeeId, await _corrections.GetCalculationEffectsAsync(new[] { employeeId }, from, to.AddDays(1)));
        // HR 补的卡选的上 / 下班与补卡单同等对待，配对与判班次不符用同一份；补卡单的类型优先
        foreach (var (id, side) in ctx.Effects.PunchSides) ctx.MakeupPunchSides.TryAdd(id, side);

        var saturdayPayTypes = SaturdayOvertimePayTypes.Parse(await _settings.GetOrNullAsync(AttendanceSettings.CalcSaturdayOvertimePayTypes));
        var exemptHireDate = await _settings.GetAsync<bool>(AttendanceSettings.CalcExemptHireDate);
        var exemptLeaveDate = await _settings.GetAsync<bool>(AttendanceSettings.CalcExemptLeaveDate);
        if (exemptHireDate || exemptLeaveDate || saturdayPayTypes.Count > 0)
        {
            var employee = await _employees.GetAsync(employeeId);
            if (exemptHireDate) ctx.HireDays = employee.HireDates.ToHashSet();
            if (exemptLeaveDate) ctx.LeaveDays = employee.LeaveDates.ToHashSet();
            ctx.SaturdayAsOvertime = employee.PayType is { } payType && saturdayPayTypes.Contains(payType);
        }
        ctx.Pairing = PunchPairingFacts.Resolve(pairingPunches,
            pairingSchedules.Select(s => (s, s.ShiftId is { } id ? ctx.Shifts.GetValueOrDefault(id)?.AsOf(s.Date) : null)).ToList(),
            ctx.MakeupPunchSides,
            PunchPairingFacts.Dropper(ctx.Effects.VoidedPunchIds, ctx.ExpiredMakeupPunchIds, ctx.MakeupMinutes),
            ctx.TimeZone);
        return ctx;
    }

    private static int CountMakeups(EmployeeDaySchedule s, Context ctx)
        => ctx.ApprovedMakeupsByDate.GetValueOrDefault(s.Date)
           + ctx.Punches.Count(p => p.PunchTimeUtc >= s.WindowStartUtc && p.PunchTimeUtc < s.WindowEndUtc
               && ctx.Effects.CountedMakeupPunchIds.Contains(p.Id) && !ctx.Effects.VoidedPunchIds.Contains(p.Id));

    private static CalculationInput BuildInput(EmployeeDaySchedule s, Context ctx)
    {
        Shift? shift = null;
        if (s.ShiftId.HasValue && !ctx.Shifts.TryGetValue(s.ShiftId.Value, out shift))
            throw new BusinessException(AttendanceErrorCodes.ShiftNotFound).WithData("ShiftId", s.ShiftId.Value);
        shift = shift?.AsOf(s.Date);
        var group = GroupOn(s, ctx);
        var leaves = ExpiredRequestFilter.Split(ctx.Leaves.Where(l => l.DateFrom <= s.Date && l.DateTo >= s.Date), s.Date, ctx.RequestCutoffUtcFor);
        var outings = ExpiredRequestFilter.Split(ctx.Outings.Where(o => o.DateFrom <= s.Date && o.DateTo >= s.Date), s.Date, ctx.RequestCutoffUtcFor);
        var trips = ExpiredRequestFilter.Split(ctx.Trips.Where(t => t.DateFrom <= s.Date && t.DateTo >= s.Date), s.Date, ctx.RequestCutoffUtcFor);
        return new CalculationInput(s, shift, group,
            ctx.Punches.Where(p => p.PunchTimeUtc >= s.WindowStartUtc && p.PunchTimeUtc < s.WindowEndUtc).ToList(),
            leaves.Kept, outings.Kept, trips.Kept,
            ctx.LeaveRules, ctx.OutingPolicy, ctx.TripPolicy, ctx.HalfDaySplitTime, ctx.StandardWorkdayMinutes, ctx.TimeZone,
            ctx.ExpiredMakeupPunchIds.Count > 0 ? ctx.ExpiredMakeupPunchIds : null,
            ctx.Effects.VoidedPunchIds.Count > 0 ? ctx.Effects.VoidedPunchIds : null,
            ctx.Effects.ExcusalFor(s.Date)?.Flags,
            leaves.Expired + outings.Expired + trips.Expired,
            ApprovedMakeupMinutes: ctx.MakeupMinutes.Approved,
            UnapprovedMakeupMinutes: ctx.MakeupMinutes.Unapproved,
            HireDayExempt: ctx.HireDays.Contains(s.Date),
            LeaveDayExempt: ctx.LeaveDays.Contains(s.Date),
            MakeupPunchSides: ctx.MakeupPunchSides,
            ScheduleConfirmed: ctx.Effects.IsScheduleConfirmed(s.Date, s.ShiftId),
            StrayPunchIds: ctx.Pairing.StrayPunchIds,
            CheckInOfCheckOut: ctx.Pairing.CheckInOfCheckOut,
            StatedChosenLeaveIds: ctx.Effects.StatedChosenLeaveIds(leaves.Kept),
            ClerkOverride: ctx.Effects.ClerkDayFor(s.Date),
            OvertimeTemplateShift: OvertimeTemplateOf(s, group, ctx),
            HalfDayByWorkMinutes: ctx.HalfDayByWorkMinutes,
            MultiSegmentWorkByOuterPunches: ctx.MultiSegmentWorkByOuterPunches,
            SegmentWorkByOnePunch: ctx.SegmentWorkByOnePunch,
            DeductRaisedLeaveFromWork: ctx.DeductRaisedLeaveFromWork,
            WholeDayOvertime: ctx.SaturdayAsOvertime && s.Date.DayOfWeek == DayOfWeek.Saturday);
    }

    private static Shift? OvertimeTemplateOf(EmployeeDaySchedule s, AttendanceGroup? group, Context ctx)
        => s.Kind != DayKind.ScheduledWorkday && group is { OvertimeEnabled: true }
           && ctx.OvertimeTemplateShiftIds.TryGetValue((group.Id, s.Date), out var id)
            ? ctx.Shifts.GetValueOrDefault(id)?.AsOf(s.Date)
            : null;

    /// <summary>这天有效的那一版组规则：组改过规则后，生效日之前的日子仍按旧版核算。只读视图，不得交给仓储写入。</summary>
    private static AttendanceGroup? GroupOn(EmployeeDaySchedule s, Context ctx)
        => s.AttendanceGroupId is { } id ? ctx.Groups.GetValueOrDefault(id)?.AsOf(s.Date) : null;
}

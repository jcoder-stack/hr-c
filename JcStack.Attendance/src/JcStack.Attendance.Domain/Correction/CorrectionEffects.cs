using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Correction;

/// <summary>某员工某区间内纠正记录对核算输入的影响：要剔掉哪些卡、哪天豁免了哪些标志。</summary>
public sealed record DayExcusal(AttendanceIssueFlags Flags, Guid CorrectionId);

public sealed class CorrectionEffects
{
    public static readonly CorrectionEffects None = new(new HashSet<Guid>(), new Dictionary<DateOnly, DayExcusal>(), new HashSet<Guid>(), new Dictionary<DateOnly, Guid?>(), new Dictionary<Guid, PunchType>());

    /// <summary>HR 选了以企微时长为准的请假，按企微审批编号记选择时的企微时长。</summary>
    public IReadOnlyList<LeaveDurationPayload> StatedChoices { get; private init; } = Array.Empty<LeaveDurationPayload>();

    public IReadOnlySet<Guid> VoidedPunchIds { get; }
    public IReadOnlyDictionary<DateOnly, DayExcusal> Excusals { get; }
    /// <summary>勾了「记补卡次数」的补卡纠正派生出的卡；按卡落在哪天的归属窗口计次，夜班次日凌晨的补卡算前一天。</summary>
    public IReadOnlySet<Guid> CountedMakeupPunchIds { get; }
    /// <summary>HR 确认过排班是对的日子与当时的班次：排的还是这个班次时，核算不判班次与打卡不符。</summary>
    public IReadOnlyDictionary<DateOnly, Guid?> ScheduleConfirmations { get; }
    /// <summary>补卡纠正派生出的卡 → HR 选的上 / 下班；没选的不在其中。</summary>
    public IReadOnlyDictionary<Guid, PunchType> PunchSides { get; }

    public CorrectionEffects(IReadOnlySet<Guid> voidedPunchIds, IReadOnlyDictionary<DateOnly, DayExcusal> excusals, IReadOnlySet<Guid> countedMakeupPunchIds,
        IReadOnlyDictionary<DateOnly, Guid?> scheduleConfirmations, IReadOnlyDictionary<Guid, PunchType> punchSides)
    {
        PunchSides = punchSides;
        VoidedPunchIds = voidedPunchIds;
        Excusals = excusals;
        CountedMakeupPunchIds = countedMakeupPunchIds;
        ScheduleConfirmations = scheduleConfirmations;
    }

    /// <summary>一线人员对账里以文员表为准的日子；同一天后选的覆盖先选的。</summary>
    public IReadOnlyDictionary<DateOnly, ClerkDayOverride> ClerkDays { get; private init; } = new Dictionary<DateOnly, ClerkDayOverride>();

    public CorrectionEffects WithStatedChoices(IReadOnlyList<LeaveDurationPayload> choices)
        => new(VoidedPunchIds, Excusals, CountedMakeupPunchIds, ScheduleConfirmations, PunchSides) { StatedChoices = choices, ClerkDays = ClerkDays };

    public CorrectionEffects WithClerkDays(IReadOnlyDictionary<DateOnly, ClerkDayOverride> days)
        => new(VoidedPunchIds, Excusals, CountedMakeupPunchIds, ScheduleConfirmations, PunchSides) { StatedChoices = StatedChoices, ClerkDays = days };

    public ClerkDayOverride? ClerkDayFor(DateOnly date) => ClerkDays.GetValueOrDefault(date);

    /// <summary>以企微时长为准、且企微时长没变过的请假；时长变了的选择不生效，按系统算。</summary>
    public IReadOnlySet<Guid>? StatedChosenLeaveIds(IEnumerable<LeaveRequest> leaves)
    {
        if (StatedChoices.Count == 0) return null;
        var ids = leaves.Where(l => StatedChoices.Any(c => c.Matches(l))).Select(l => l.Id).ToHashSet();
        return ids.Count > 0 ? ids : null;
    }

    public bool IsScheduleConfirmed(DateOnly date, Guid? shiftId)
        => ScheduleConfirmations.TryGetValue(date, out var confirmed) && confirmed == shiftId;

    public DayExcusal? ExcusalFor(DateOnly date) => Excusals.GetValueOrDefault(date);
}

public class CorrectionEffectResolver : DomainService
{
    private readonly IPunchRecordRepository _punches;

    public CorrectionEffectResolver(IPunchRecordRepository punches) => _punches = punches;

    /// <summary>把生效中的纠正翻译成核算输入。作废打卡按 Id 定位，同一张企微卡重新导入后 Id 会变，再按外部编号补一次。</summary>
    public virtual async Task<CorrectionEffects> ResolveAsync(Guid employeeId, IReadOnlyCollection<AttendanceCorrection> active)
    {
        if (active.Count == 0) return CorrectionEffects.None;

        var voided = new HashSet<Guid>();
        var excusals = new Dictionary<DateOnly, DayExcusal>();
        var counted = new HashSet<Guid>();
        var scheduleConfirmed = new Dictionary<DateOnly, Guid?>();
        var sides = new Dictionary<Guid, PunchType>();
        var statedChoices = new List<LeaveDurationPayload>();
        var clerkDays = new Dictionary<DateOnly, ClerkDayOverride>();
        foreach (var correction in active.OrderBy(c => c.CreationTime).ThenBy(c => c.Id))
        {
            switch (correction.ReadPayload())
            {
                case VoidPunchPayload p:
                    voided.Add(p.PunchId);
                    if (!string.IsNullOrWhiteSpace(p.ExternalRecordId))
                    {
                        var current = await _punches.FindByExternalRecordIdAsync(employeeId, p.ExternalRecordId!);
                        if (current != null) voided.Add(current.Id);
                    }
                    break;
                case ExcuseDayPayload p:
                    for (var date = correction.DateFrom; date <= correction.DateTo; date = date.AddDays(1))
                        excusals[date] = excusals.TryGetValue(date, out var existing)
                            ? existing with { Flags = existing.Flags | p.ExcusedFlags }
                            : new DayExcusal(p.ExcusedFlags, correction.Id);
                    break;
                case AddPunchPayload p when correction.DerivedPunchId is { } derived:
                    if (p.CountAsMakeup) counted.Add(derived);
                    if (p.Side is { } side) sides[derived] = side;
                    break;
                case ConfirmSchedulePayload p:
                    for (var date = correction.DateFrom; date <= correction.DateTo; date = date.AddDays(1)) scheduleConfirmed[date] = p.ShiftId;
                    break;
                case LeaveDurationPayload p:
                    // 同一张单后选的覆盖先选的；选系统就是按系统算，不留效果
                    statedChoices.RemoveAll(c => c.ExternalRecordId == p.ExternalRecordId);
                    if (p.Side == LeaveDurationSide.Stated) statedChoices.Add(p);
                    break;
                case ClerkDayPayload p:
                    clerkDays[correction.DateFrom] = new ClerkDayOverride(p.Hours, p.Marks, p.Overtime, correction.Id, p.AdoptOvertime, p.KeepSystemLeaveType);
                    break;
            }
        }
        return new CorrectionEffects(voided, excusals, counted, scheduleConfirmed, sides).WithStatedChoices(statedChoices).WithClerkDays(clerkDays);
    }
}

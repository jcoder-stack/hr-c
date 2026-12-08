using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>某考勤组自生效日起的加班起算时刻、凌晨截止时刻、最晚卡门槛与午休起止；起算与截止都空表示这个组从该日起不统计。</summary>
public class OvertimeMachineRule : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid AttendanceGroupId { get; private set; }
    public virtual DateOnly EffectiveFrom { get; private set; }
    /// <summary>相对当日 00:00 的起算时刻。</summary>
    public virtual TimeSpan? StartTime { get; private set; }
    /// <summary>相对当日 00:00 的凌晨截止时刻：早于它的卡归前一天。</summary>
    public virtual TimeSpan? NightCutoff { get; private set; }

    /// <summary>相对当日 00:00：工作日末卡早于它，有效时长1 记 0；空即没有门槛。</summary>
    public virtual TimeSpan? MinLastPunch { get; private set; }

    /// <summary>相对当日 00:00：非工作日的起止完整盖住午休时扣掉整段；起止都空即不扣。</summary>
    public virtual TimeSpan? LunchStart { get; private set; }
    public virtual TimeSpan? LunchEnd { get; private set; }

    protected OvertimeMachineRule() { }

    public OvertimeMachineRule(Guid id, Guid? tenantId, Guid attendanceGroupId, DateOnly effectiveFrom) : base(id)
    {
        TenantId = tenantId;
        AttendanceGroupId = attendanceGroupId;
        EffectiveFrom = effectiveFrom;
    }

    public virtual void SetTimes(TimeSpan startTime, TimeSpan nightCutoff, TimeSpan? minLastPunch = null, TimeSpan? lunchStart = null, TimeSpan? lunchEnd = null)
    {
        if (startTime < TimeSpan.Zero || startTime >= TimeSpan.FromHours(24) || nightCutoff <= TimeSpan.Zero || nightCutoff >= startTime)
            throw new BusinessException(AttendanceErrorCodes.OvertimeMachineRuleTimesInvalid);
        if (minLastPunch <= startTime || minLastPunch >= TimeSpan.FromHours(24))
            throw new BusinessException(AttendanceErrorCodes.OvertimeMachineRuleMinLastPunchInvalid);
        if (lunchStart.HasValue != lunchEnd.HasValue || lunchStart < TimeSpan.Zero || lunchEnd <= lunchStart || lunchEnd >= TimeSpan.FromHours(24))
            throw new BusinessException(AttendanceErrorCodes.OvertimeMachineRuleLunchInvalid);
        StartTime = startTime;
        NightCutoff = nightCutoff;
        MinLastPunch = minLastPunch;
        LunchStart = lunchStart;
        LunchEnd = lunchEnd;
    }

    public virtual void Stop()
    {
        StartTime = null;
        NightCutoff = null;
        MinLastPunch = null;
        LunchStart = null;
        LunchEnd = null;
    }

    /// <summary>同一考勤组的规则里某天适用的那条；没有规则或已停止统计返回空。</summary>
    public static MachineRule? EffectiveOn(IEnumerable<OvertimeMachineRule> rulesOfGroup, DateOnly day)
        => rulesOfGroup.Where(r => r.EffectiveFrom <= day).MaxBy(r => r.EffectiveFrom) is { StartTime: { } start, NightCutoff: { } cutoff } rule
            ? new MachineRule(start, cutoff, rule.MinLastPunch, rule.LunchStart, rule.LunchEnd)
            : null;
}

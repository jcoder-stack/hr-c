using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;
using Volo.Abp.Domain.Values;

namespace JcStack.Attendance.Calculation;

public class AppliedRequest : ValueObject
{
    public virtual AppliedRequestKind Kind { get; private set; }
    public virtual Guid RequestId { get; private set; }
    public virtual LeaveType? LeaveType { get; private set; }
    public virtual int RawMinutes { get; private set; }
    public virtual int EffectiveMinutes { get; private set; }
    /// <summary>几张相连请假中起步的那张记整串在班内的分钟，解释折算原因时用；其余为空。</summary>
    public virtual int? ChainMinutes { get; private set; }
    /// <summary>请假的开始或结束时刻零碎，系统按实际分钟计入；供事后核对单据时刻是否填错。</summary>
    public virtual bool FragmentedTime { get; private set; }
    /// <summary>HR 确认以企微统计时长为准，按企微时长计入。</summary>
    public virtual bool StatedPreferred { get; private set; }
    /// <summary>以企微为准时系统本来算的分钟，假勤对比要两边对照；其余为空。</summary>
    public virtual int? SystemMinutes { get; private set; }
    /// <summary>口径开了「班外照单据计入」时，原始与采用分钟里含的上班前、下班后的分钟；其余为 0。</summary>
    public virtual int OutsideShiftMinutes { get; private set; }

    protected AppliedRequest() { }
    public AppliedRequest(AppliedRequestOutcome o) { Kind = o.Kind; RequestId = o.RequestId; LeaveType = o.LeaveType; RawMinutes = o.RawMinutes; EffectiveMinutes = o.EffectiveMinutes; ChainMinutes = o.ChainMinutes; FragmentedTime = o.FragmentedTime; StatedPreferred = o.StatedPreferred; SystemMinutes = o.SystemMinutes; OutsideShiftMinutes = o.OutsideShiftMinutes; }
    public virtual AppliedRequestOutcome ToOutcome() => new(Kind, RequestId, LeaveType, RawMinutes, EffectiveMinutes, ChainMinutes, FragmentedTime, StatedPreferred, SystemMinutes, OutsideShiftMinutes);
    protected override IEnumerable<object> GetAtomicValues() { yield return Kind; yield return RequestId; yield return LeaveType!; yield return RawMinutes; yield return EffectiveMinutes; yield return ChainMinutes!; yield return FragmentedTime; yield return StatedPreferred; yield return SystemMinutes!; yield return OutsideShiftMinutes; }

    // ABP 的 ValueObject 只提供 ValueEquals，不覆写 Equals/GetHashCode，需自行接入才能让 SequenceEqual 等按值比较
    public override bool Equals(object? obj) => obj != null && ValueEquals(obj);
    public override int GetHashCode() => GetAtomicValues().Aggregate(17, (hash, v) => hash * 31 + (v?.GetHashCode() ?? 0));
}

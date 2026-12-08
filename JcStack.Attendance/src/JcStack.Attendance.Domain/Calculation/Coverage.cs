using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Calculation;

/// <summary>三类申请落到当日的 UTC 覆盖区间；同一分钟优先级 请假 > 出差 > 外出。</summary>
public sealed class Coverage
{
    public IntervalSet Leave { get; }
    public IntervalSet Outing { get; }
    public IntervalSet Trip { get; }
    public IntervalSet All { get; }
    /// <summary>请假申请本身的时段，不含起步补足；同一段时间按请假计、压过出差和外出。</summary>
    public IntervalSet LeaveRequested { get; }
    /// <summary>不算工时的请假时段：请假申请本身，加上起步补足里没被外出、出差占用的部分。</summary>
    public IntervalSet LeaveTime { get; }
    /// <summary>外出、出差里算工时的部分：被请假申请占掉的时段按请假，不算工时。</summary>
    public IntervalSet WorkingRequests { get; }
    public IntervalSet LeaveAndTrip { get; }
    public IReadOnlyDictionary<Guid, IntervalSet> ByRequest { get; }
    /// <summary>每张请假所在的相连请假串；没有登记的请假自成一串。</summary>
    public IReadOnlyDictionary<Guid, LeaveChain> LeaveChains { get; }

    /// <param name="leave">请假时段，含起步补足。</param>
    /// <param name="leaveRequested">请假申请本身的时段；不传即与 <paramref name="leave"/> 相同。</param>
    public Coverage(IntervalSet leave, IntervalSet outing, IntervalSet trip, IReadOnlyDictionary<Guid, IntervalSet> byRequest,
        IReadOnlyDictionary<Guid, LeaveChain>? leaveChains = null, IntervalSet? leaveRequested = null)
    {
        Leave = leave; Outing = outing; Trip = trip; ByRequest = byRequest; LeaveChains = leaveChains ?? new Dictionary<Guid, LeaveChain>();
        All = leave.Union(outing).Union(trip);
        LeaveRequested = leaveRequested ?? leave;
        LeaveTime = LeaveRequested.Union(leave.Subtract(outing).Subtract(trip));
        WorkingRequests = outing.Union(trip).Subtract(LeaveRequested);
        LeaveAndTrip = leave.Union(trip);
    }

    public static readonly Coverage None = new(IntervalSet.Empty, IntervalSet.Empty, IntervalSet.Empty, new Dictionary<Guid, IntervalSet>());
}

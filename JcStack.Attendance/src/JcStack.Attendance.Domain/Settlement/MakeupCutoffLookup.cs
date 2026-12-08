using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Settlement;

/// <summary>补卡核算截止的取法：所补日期所属周期结束后 N 天的当地日终，补卡须在此前提交。优先用已建周期，
/// 因为周期起始日改过之后已建周期可能被截短，落不进任何已建周期时才按起始日派生。</summary>
public sealed class MakeupCutoffLookup
{
    private readonly IReadOnlyList<PeriodRange> _periods;
    private readonly int _startDay;
    private readonly int? _days;
    private readonly TimeZoneInfo _tz;

    public MakeupCutoffLookup(IReadOnlyList<PeriodRange> periods, int startDay, int? days, TimeZoneInfo tz)
    {
        _periods = periods;
        _startDay = startDay;
        _days = days;
        _tz = tz;
    }

    /// <summary>设置为空即不设截止。</summary>
    public bool IsEnabled => _days != null;

    public DateTime? CutoffUtcFor(DateOnly date)
    {
        if (_days == null) return null;
        var range = _periods.FirstOrDefault(p => p.From <= date && date <= p.To) ?? PeriodCalendar.Derive(date, _startDay);
        return LocalTime.ToUtc(range.To.AddDays(_days.Value + 1), TimeSpan.Zero, _tz);
    }
}

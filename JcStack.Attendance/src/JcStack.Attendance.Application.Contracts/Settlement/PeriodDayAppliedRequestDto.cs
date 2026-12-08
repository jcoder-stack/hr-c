using System;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Settlement;

/// <summary>某天核算实际采用的一张申请及其当天计入的分钟；同一张单跨多天时每天各一项。</summary>
[Serializable]
public class PeriodDayAppliedRequestDto
{
    public Guid RequestId { get; set; }
    public AppliedRequestKind Kind { get; set; }
    public LeaveType? LeaveType { get; set; }
    /// <summary>扣掉被占用时段后、取整与起步之前的分钟。</summary>
    public int RawMinutes { get; set; }
    public int EffectiveMinutes { get; set; }
    /// <summary>采用时长与原始时长不同时的折算原因；相同或解释不出原因时为空。</summary>
    public RequestAdjustmentDto? Adjustment { get; set; }
    /// <summary>当天分钟折成的天数，口径同月报的请假天（按当日排班分钟折算、单日封顶 1 天）；未取整，调用方求和后再取整。</summary>
    public decimal EffectiveDays { get; set; }
}

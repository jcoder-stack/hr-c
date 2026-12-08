using System;
using JcStack.Attendance.Request;
using JcStack.Attendance.Calculation;

namespace JcStack.Attendance.Settlement;

/// <summary>周期内某天被申请口径折算过的一张申请（采用时长与单据原始时长不同）。</summary>
[Serializable]
public class AdjustedRequestDto
{
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
    public DateOnly Date { get; set; }
    public Guid RequestId { get; set; }
    public AppliedRequestKind Kind { get; set; }
    public LeaveType? LeaveType { get; set; }
    public int RawMinutes { get; set; }
    public int EffectiveMinutes { get; set; }
    public RequestAdjustmentDto? Adjustment { get; set; }
    public DateOnly? RequestDateFrom { get; set; }
    public DateOnly? RequestDateTo { get; set; }
    public string? StatedText { get; set; }
}

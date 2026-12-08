using System;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Serializable]
public class RequestPolicyDto : ExtensibleFullAuditedEntityDto<Guid>
{
    public RequestKind Kind { get; set; }
    public LeaveType? LeaveType { get; set; }
    public LeaveDurationBasis DurationBasis { get; set; }
    public int MinimumMinutes { get; set; }
    public int RoundingMinutes { get; set; }
    public RoundingMode RoundingMode { get; set; }
    public bool DeductLunch { get; set; }
    public DurationUnit Unit { get; set; }
    public int MinimumHalfDays { get; set; }
    public bool CountOutsideShift { get; set; }
}

using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Calculation;

[Serializable]
public class RecalculationRunDto : EntityDto<Guid>
{
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public List<Guid> EmployeeIds { get; set; } = new();
    public RecalculationRunStatus Status { get; set; }
    public int TotalDays { get; set; }
    public int Succeeded { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public string? AbandonReason { get; set; }
    public DateTime? AbandonedAtUtc { get; set; }
    public DateTime CreationTime { get; set; }
    public List<RecalculationFailedItemDto> FailedItems { get; set; } = new();
}

using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class ScheduleOverrideDto : ExtensibleFullAuditedEntityDto<Guid>
{
    public ScheduleOverrideScope Scope { get; set; }
    public Guid TargetId { get; set; }
    public DateOnly Date { get; set; }
    public ScheduleOverrideKind Kind { get; set; }
    public Guid? ShiftId { get; set; }
    public string? Reason { get; set; }
    /// <summary>这条覆盖是一线人员对账「以文员为准」一并排上的，记的是那条纠正；HR 手工排的为空。删掉它，那条选择随之失效。</summary>
    public Guid? CorrectionId { get; set; }
}

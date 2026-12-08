using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Correction;

[Serializable]
public class GetCorrectionListInput : PagedAndSortedResultRequestDto
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public Guid? EmployeeId { get; set; }
    public CorrectionKind? Kind { get; set; }
    public CorrectionStatus? Status { get; set; }
}

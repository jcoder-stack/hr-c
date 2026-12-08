using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Import;

[Serializable]
public class ImportBatchRowDto : EntityDto<Guid>
{
    public int RowNo { get; set; }
    public ImportRowOutcome Outcome { get; set; }
    public string? ExternalRecordId { get; set; }
    public string? EmployeeExternalId { get; set; }
    public string Message { get; set; } = null!;
}

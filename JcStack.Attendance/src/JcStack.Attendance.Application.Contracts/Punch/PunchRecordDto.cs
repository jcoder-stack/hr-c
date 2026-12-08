using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Punch;

[Serializable]
public class PunchRecordDto : EntityDto<Guid>
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? WeComAccount { get; set; }
    public DateTime PunchTimeUtc { get; set; }
    public PunchSource Source { get; set; }
    /// <summary>由企微接口同步写入；否则企微来源的卡来自导入的文件。</summary>
    public bool IsApiSynced { get; set; }
    public PunchKind Kind { get; set; }
    public string ExternalRecordId { get; set; } = null!;
    public Guid? ImportBatchId { get; set; }
    /// <summary>非空表示 HR 人工补的卡。</summary>
    public Guid? CorrectionId { get; set; }
    public string? Remark { get; set; }
}

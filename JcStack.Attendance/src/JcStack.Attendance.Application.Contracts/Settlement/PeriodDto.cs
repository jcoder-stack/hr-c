using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class PeriodDto : EntityDto<Guid>
{
    public string Code { get; set; } = null!;
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public PeriodStatus Status { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    public Guid? ClosedBy { get; set; }
    /// <summary>封账人显示名，只在工作台 GetAsync 回填、列表接口恒为空；未接入身份系统或用户已删除时也为空，由调用方回退显示 id。</summary>
    public string? ClosedByName { get; set; }
    public DateTime? ReopenedAtUtc { get; set; }
    public Guid? ReopenedBy { get; set; }
    /// <summary>重开人显示名；取不到时为空，语义同 <see cref="ClosedByName"/>。</summary>
    public string? ReopenedByName { get; set; }
    public string? ReopenReason { get; set; }
    public DateTime? SummarizedAtUtc { get; set; }
    public int SummarizedEmployees { get; set; }
    public int? StandardWorkdayMinutesSnapshot { get; set; }
}

using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Import;

[Serializable]
public class ImportBatchDto : ExtensibleFullAuditedEntityDto<Guid>
{
    public ImportKind Kind { get; set; }
    public string FileName { get; set; } = null!;
    public bool DryRun { get; set; }
    public ImportBatchStatus Status { get; set; }
    public ImportBatchOrigin Origin { get; set; }
    public Guid? SyncRunId { get; set; }
    public DateOnly? DataFrom { get; set; }
    public DateOnly? DataTo { get; set; }
    public int TotalRows { get; set; }
    public int Created { get; set; }
    public int Updated { get; set; }
    public int Revoked { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public string? FailureMessage { get; set; }
    /// <summary>同类有更晚的实跑批次时为其 Id，本批不能回滚；只在详情接口回填。</summary>
    public Guid? SupersededByBatchId { get; set; }
    public List<ImportBatchRowDto> Rows { get; set; } = new();
    /// <summary>跳过的原因与条数，各值之和等于 <see cref="Skipped"/>；只在详情接口回填。</summary>
    public List<ImportBatchSkipDto> Skips { get; set; } = new();
    /// <summary>本批数据落到的考勤周期；只对进核算或进月报的实跑批次、只在详情接口回填。</summary>
    public List<ImportBatchPeriodDto> Periods { get; set; } = new();
    /// <summary>排班表导入或撤回后跟着入队重算的人数；只在导入与撤回的返回里有值，其余为 null。</summary>
    public int? RecalculatingEmployees { get; set; }
    /// <summary>排班表导入或撤回后，因没有重算权限而没有发起重算。</summary>
    public bool RecalculationNotPermitted { get; set; }
}

[Serializable]
public class ImportBatchPeriodDto
{
    public string Code { get; set; } = null!;
    public bool IsClosed { get; set; }
}

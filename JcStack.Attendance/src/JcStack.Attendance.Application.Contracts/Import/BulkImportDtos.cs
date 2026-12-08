using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using JcStack.Attendance.Calculation;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Content;

namespace JcStack.Attendance.Import;

public class CreateBulkImportInput
{
    [Required] public List<IRemoteStreamContent> Files { get; set; } = new();
    /// <summary>HR 花名册所属月份（取该月任一天）；也决定默认重算哪一期。</summary>
    public DateOnly? Month { get; set; }
    /// <summary>导完要重算的周期编码（yyyy-MM）。省略时有重算权限就默认所属月份那一期，没有就不核算；传空列表表示只导入。</summary>
    public List<string>? RecalculatePeriods { get; set; }
    /// <summary>无人值守入口用：预览没有阻止项就直接开始导入。</summary>
    public bool StartImmediately { get; set; }
    public BulkImportSource Source { get; set; } = BulkImportSource.Ui;
}

public class UpdateBulkImportOptionsInput
{
    public DateOnly? Month { get; set; }
    /// <summary>换所属月份时由调用方一起换掉旧月份那一期，服务端按原样保存。</summary>
    [Required] public List<string> RecalculatePeriods { get; set; } = null!;
}

public class UpdateBulkImportItemInput { public bool Excluded { get; set; } }

public class BulkImportTaskSummaryDto : EntityDto<Guid>
{
    public BulkImportStatus Status { get; set; }
    public BulkImportSource Source { get; set; }
    public DateOnly? Month { get; set; }
    public List<string> RecalculatePeriods { get; set; } = new();
    public int FileCount { get; set; }
    public int RunCount { get; set; }
    public int SkippedPeriodCount { get; set; }
    public Guid? CreatorId { get; set; }
    public string? CreatorName { get; set; }
    public DateTime CreationTime { get; set; }
}

public class BulkImportTaskDto : BulkImportTaskSummaryDto
{
    public bool StartImmediately { get; set; }
    public string? StopReason { get; set; }
    public bool WaitTimedOut { get; set; }
    public List<BulkImportBlocker> Blockers { get; set; } = new();
    public List<BulkImportFileDto> Files { get; set; } = new();
    public List<BulkImportPeriodDto> Periods { get; set; } = new();
    /// <summary>待确认时的周期影响预估：按未移出项的数据区间算，与导完后实际发起的口径相同。其余状态为空。</summary>
    public List<BulkImportPeriodDto> EstimatedPeriods { get; set; } = new();
    /// <summary>暂存在本任务各批次上、等待绑定的账号数与行数。</summary>
    public int PendingAccountCount { get; set; }
    public int PendingRowCount { get; set; }
}

public class BulkImportFileDto : EntityDto<Guid>
{
    public int UploadIndex { get; set; }
    public string FileName { get; set; } = null!;
    public long Length { get; set; }
    public FileRecognition? Recognition { get; set; }
    public string? SheetNames { get; set; }
    public string? UnusedSheets { get; set; }
    public string? Message { get; set; }
    public List<BulkImportItemDto> Items { get; set; } = new();
}

public class BulkImportItemDto : EntityDto<Guid>
{
    public ImportKind Kind { get; set; }
    public string Sheet { get; set; } = null!;
    public string? AuxiliarySheets { get; set; }
    public string? Warning { get; set; }
    public int ExecutionOrder { get; set; }
    public bool Excluded { get; set; }
    public bool Previewed { get; set; }
    public string? PreviewFailure { get; set; }
    public int TotalRows { get; set; }
    public DateOnly? DataFrom { get; set; }
    public DateOnly? DataTo { get; set; }
    public int ParseErrorCount { get; set; }
    public DateOnly? DominantMonth { get; set; }
    /// <summary>试运行批次：花名册与排班表在预览时各跑一次，不写数据。</summary>
    public Guid? PreviewBatchId { get; set; }
    /// <summary>试运行整份失败的原因（花名册与排班表共用；只有花名册的会阻止导入）。</summary>
    public string? RosterPreviewFailure { get; set; }
    /// <summary>试运行批次的计数与提醒行，供预览卡片直接显示。</summary>
    public ImportBatchDto? PreviewBatch { get; set; }
    public Guid? BatchId { get; set; }
    /// <summary>正式批次的计数与整批警告（行号为 0 的警告行），导入完成后才有。</summary>
    public ImportBatchDto? Batch { get; set; }
    public BulkImportItemOutcome Outcome { get; set; }
    public string? FailureMessage { get; set; }
    public List<BulkImportIssueDto> Issues { get; set; } = new();
}

public class BulkImportIssueDto
{
    public BulkImportIssueKind Kind { get; set; }
    public int? RowNo { get; set; }
    public string? ExternalRecordId { get; set; }
    public string? Account { get; set; }
    public string Message { get; set; } = null!;
    public int Count { get; set; }
}

public class BulkImportPeriodDto
{
    public string PeriodCode { get; set; } = null!;
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public Guid? RunId { get; set; }
    public RecalculationRunStatus? RunStatus { get; set; }
    public BulkImportPeriodSkip? Skip { get; set; }
    public string? ErrorCode { get; set; }
}

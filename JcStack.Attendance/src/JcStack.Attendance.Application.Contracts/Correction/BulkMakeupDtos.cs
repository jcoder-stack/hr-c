using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using JcStack.Attendance.Request;
using Volo.Abp.Content;

namespace JcStack.Attendance.Correction;

/// <summary>批量补卡对话框：每类缺卡的人天数，以及因没有企微账号而不会导出的人数。</summary>
public class BulkMakeupSummaryDto
{
    public List<BulkMakeupCategoryCountDto> Categories { get; set; } = new();
    public int NoAccountPeople { get; set; }
}

public class BulkMakeupCategoryCountDto
{
    public BulkMakeupCategory Category { get; set; }
    public int People { get; set; }
    public int Days { get; set; }
}

/// <summary>两个筛选为空都表示不限。</summary>
public class BulkMakeupExportInput
{
    public List<BulkMakeupCategory>? Categories { get; set; }
    public List<Guid>? AttendanceGroupIds { get; set; }
}

public class BulkMakeupFileInput
{
    public IRemoteStreamContent File { get; set; } = null!;
}

/// <summary>不经 Excel 按条目提交（对话里批量补卡）；判定与上传文件完全相同，错误与跳过的行号是条目序号（从 1 起）。</summary>
public class BulkMakeupEntriesInput
{
    [Required]
    public List<BulkMakeupEntryDto> Entries { get; set; } = new();
}

public class BulkMakeupEntryDto
{
    [Required]
    public string WeComAccount { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public List<BulkMakeupEntryCardDto> Cards { get; set; } = new();
    /// <summary>为空按「否」。</summary>
    public bool? CountAsMakeup { get; set; }
    public string Remark { get; set; } = string.Empty;
}

public class BulkMakeupEntryCardDto
{
    /// <summary>第几段；为空取这一天这一侧唯一缺的那张卡，分不清时报错。</summary>
    public int? Segment { get; set; }
    public PunchType Side { get; set; }
    /// <summary>HH:mm、次日 HH:mm 或 yyyy-MM-dd HH:mm，与补卡表的格子相同。</summary>
    [Required]
    public string Time { get; set; } = string.Empty;
}

/// <summary>预览：将补多少张卡、跳过哪些、错在哪；有任何错误不能导入。</summary>
public class BulkMakeupPreviewDto
{
    public int Cards { get; set; }
    public int People { get; set; }
    public int Days { get; set; }
    public List<BulkMakeupSkipDto> Skipped { get; set; } = new();
    public List<BulkMakeupErrorDto> Errors { get; set; } = new();
}

public class BulkMakeupSkipDto
{
    public int Row { get; set; }
    public string WeComAccount { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public string Column { get; set; } = string.Empty;
    public BulkMakeupSkipReason Reason { get; set; }
}

public class BulkMakeupErrorDto
{
    /// <summary>Excel 行号；为空是整份文件的问题。</summary>
    public int? Row { get; set; }
    public string? WeComAccount { get; set; }
    public DateOnly? Date { get; set; }
    public string? Column { get; set; }
    public BulkMakeupErrorKind Kind { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class BulkMakeupImportResultDto
{
    public int Cards { get; set; }
    /// <summary>补了卡的人数，也是排上的重算作业数。</summary>
    public int People { get; set; }
    public int Days { get; set; }
}

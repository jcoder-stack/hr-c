using System;
using System.Collections.Generic;
using Volo.Abp.Content;

namespace JcStack.Attendance.Correction;

/// <summary>批量豁免旷工对话框：可导出的旷工人天数，以及因没有企微账号而不会导出的人数。</summary>
public class BulkExcuseSummaryDto
{
    public int People { get; set; }
    public int Days { get; set; }
    public int NoAccountPeople { get; set; }
    public int NoAccountDays { get; set; }

    /// <summary>还旷工、但 HR 已下过结论（确认无误、以文员为准等）而不列的天。</summary>
    public int ConcludedDays { get; set; }

    /// <summary>今天还没过完而不列的旷工天。核算异常的旷工天数 = 可导出 + 无账号 + 已下结论 + 今天。</summary>
    public int TodayDays { get; set; }
}

/// <summary>考勤组为空表示不限。</summary>
public class BulkExcuseExportInput
{
    public List<Guid>? AttendanceGroupIds { get; set; }
}

public class BulkExcuseFileInput
{
    public IRemoteStreamContent File { get; set; } = null!;
}

/// <summary>预览：将豁免多少天、跳过哪些、错在哪；有任何错误不能导入。</summary>
public class BulkExcusePreviewDto
{
    public int Days { get; set; }
    public int People { get; set; }
    public List<BulkExcuseSkipDto> Skipped { get; set; } = new();
    public List<BulkExcuseErrorDto> Errors { get; set; } = new();
}

public class BulkExcuseSkipDto
{
    public int Row { get; set; }
    public string WeComAccount { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public BulkExcuseSkipReason Reason { get; set; }
}

public class BulkExcuseErrorDto
{
    /// <summary>Excel 行号；为空是整份文件的问题。</summary>
    public int? Row { get; set; }
    public string? WeComAccount { get; set; }
    public DateOnly? Date { get; set; }
    public string? Column { get; set; }
    public BulkExcuseErrorKind Kind { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class BulkExcuseImportResultDto
{
    public int Days { get; set; }
    /// <summary>豁免了的人数，也是排上的重算作业数。</summary>
    public int People { get; set; }
}

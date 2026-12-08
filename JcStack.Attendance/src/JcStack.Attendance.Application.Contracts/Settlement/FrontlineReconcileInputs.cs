using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace JcStack.Attendance.Settlement;

public class FrontlineDecisionBatchInput
{
    /// <summary>对账页当前的对比项：没勾加班时以文员为准只采用正班行与符号、加班照系统；没勾假别时系统当天有请假的假别照系统、只把时长调成文员的。</summary>
    public FrontlineCompareItems CompareItems { get; set; } = FrontlineCompareItems.Default;
    /// <summary>技术上限：一次最多 500 天。</summary>
    [Required, MinLength(1), MaxLength(500)]
    public List<FrontlineDecisionInput> Items { get; set; } = new();
}

public class FrontlineDecisionInput
{
    public Guid EmployeeId { get; set; }
    public DateOnly Date { get; set; }
    public FrontlineDecision Decision { get; set; }
    /// <summary>文员这一格的小时数、符号与原样文字，与对账结果里的一致；记进选择里，文员表之后改了能看出来。</summary>
    public decimal? Hours { get; set; }
    /// <summary>文员这天加班行的小时数，没写为 0；当天所在组统计加班时以文员为准记为当天加班，不统计的不记。</summary>
    public decimal Overtime { get; set; }
    public ClerkMarks Marks { get; set; }
    [StringLength(AttendanceConsts.MaxNameLength)]
    public string Text { get; set; } = "";
    /// <summary>来自哪份文件哪张表。</summary>
    [Required, StringLength(AttendanceConsts.MaxFileNameLength)]
    public string Source { get; set; } = null!;
}

public class FrontlineRevokeInput
{
    public Guid EmployeeId { get; set; }
    public DateOnly Date { get; set; }
}

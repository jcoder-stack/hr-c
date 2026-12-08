using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Sync;

/// <summary>最近审批单里出现过的文本 / 单选控件，按单据种类分组；不含控件值。</summary>
[Serializable]
public class WeComApprovalControlsDto
{
    public WeComApprovalControlGroupDto Leave { get; set; } = new();
    public WeComApprovalControlGroupDto Outing { get; set; } = new();
    public WeComApprovalControlGroupDto Trip { get; set; } = new();
    public WeComApprovalControlGroupDto Makeup { get; set; } = new();
}

[Serializable]
public class WeComApprovalControlGroupDto
{
    /// <summary>这一类最近 31 天没有提交过单据，因而无从列出控件。</summary>
    public bool NoRecentApprovals { get; set; }

    /// <summary>按出现张数降序、再按标题排序。</summary>
    public List<WeComApprovalControlDto> Controls { get; set; } = [];
}

[Serializable]
public class WeComApprovalControlDto
{
    public string Id { get; set; } = null!;
    public string? Title { get; set; }

    /// <summary>企微控件名：Text / Textarea / Selector。</summary>
    public string Type { get; set; } = null!;

    /// <summary>抽样的单据里有几张带这个控件。</summary>
    public int Count { get; set; }
}

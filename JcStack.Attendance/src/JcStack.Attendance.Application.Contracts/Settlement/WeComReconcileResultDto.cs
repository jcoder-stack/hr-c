using System;
using System.Collections.Generic;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class WeComReconcileResultDto
{
    public string PeriodCode { get; set; } = null!;
    public string? FileName { get; set; }
    /// <summary>这份月报上传保存的时间；为空表示这个周期还没上传过。</summary>
    public DateTime? SavedAtUtc { get; set; }
    public string? SavedByName { get; set; }
    public DateTime? SummarizedAtUtc { get; set; }
    /// <summary>汇总之后又重算过、改过配置或导入过新数据：系统这边的数字可能过时，结果照常给出。</summary>
    public bool SummaryOutdated { get; set; }
    public int ReportPeople { get; set; }
    /// <summary>与企微月报对上账号、所有可比列都一致的人数。</summary>
    public int AgreePeople { get; set; }
    public int DifferPeople { get; set; }
    /// <summary>人工核算的人：整行不比，以 HR 人工核算表为准。</summary>
    public int NotComparedPeople { get; set; }
    public List<WeComReconcileColumnDto> Columns { get; set; } = new();
    /// <summary>对上账号的人，有差异的排前面；只带有差异、认不出或不比的格子，一致的格子不回传。</summary>
    public List<WeComReconcilePersonDto> People { get; set; } = new();
    public List<WeComReconcileWhoDto> OnlyInWeCom { get; set; } = new();
    public List<WeComReconcileWhoDto> OnlyInHrc { get; set; } = new();
    /// <summary>认得但不比的列（加班、逐日状态等）。</summary>
    public List<string> NotComparedColumns { get; set; } = new();
    /// <summary>认不出、整列没比的列。</summary>
    public List<string> UnknownColumns { get; set; } = new();
}

[Serializable]
public class WeComReconcileColumnDto
{
    public string Key { get; set; } = null!;
    public string Unit { get; set; } = null!;
    public int Agree { get; set; }
    public int Differ { get; set; }
    public int NotCompared { get; set; }
    public decimal TheirsTotal { get; set; }
    public decimal OursTotal { get; set; }
}

[Serializable]
public class WeComReconcileWhoDto
{
    public Guid? EmployeeId { get; set; }
    public string? Account { get; set; }
    public string? Name { get; set; }
    public string? Department { get; set; }
}

[Serializable]
public class WeComReconcilePersonDto : WeComReconcileWhoDto
{
    public SettlementMode SettlementMode { get; set; }
    public List<WeComReconcileCellDto> Cells { get; set; } = new();
}

[Serializable]
public class WeComReconcileCellDto
{
    public string Column { get; set; } = null!;
    public string Unit { get; set; } = null!;
    public WeComReconcileCellStatus Status { get; set; }
    /// <summary>企微这一格原样；空格为空串。</summary>
    public string TheirText { get; set; } = "";
    public decimal? Theirs { get; set; }
    /// <summary>系统的值，已按这一列的比对精度取整。</summary>
    public decimal? Ours { get; set; }
    /// <summary>按天计的列：企微天数按我们这类记录每天平均时长折出的小时；我们没有这类记录时为空。</summary>
    public decimal? TheirHours { get; set; }
    public decimal? OurHours { get; set; }
}

using System;
using System.Collections.Generic;
using JcStack.Attendance.Punch;

namespace JcStack.Attendance.Settlement;

/// <summary>这个人这个周期的企微打卡记录：企微接口实时查询的结果，或已导入文件的原文（单元格不做任何换算）。</summary>
[Serializable]
public class EmployeeWeComRecordsDto
{
    public string? WeComAccount { get; set; }
    public WeComRecordsSource Source { get; set; }
    /// <summary>没用上实时查询的原因；Source 为 Live、没绑定账号或周期还没开始时为 None。</summary>
    public WeComLiveUnavailableReason UnavailableReason { get; set; }
    /// <summary>给 HR 看的短句，不含密钥等敏感信息；UnavailableReason 为 None 时为空。</summary>
    public string? UnavailableMessage { get; set; }
    /// <summary>实时查询发生的时刻；Source 为 File 时为空。</summary>
    public DateTime? QueriedAtUtc { get; set; }
    /// <summary>「概况统计与打卡明细」：每天一行。</summary>
    public WeComRawTableDto Summary { get; set; } = new();
    /// <summary>「打卡详情」：每个打卡槽位一行。</summary>
    public WeComRawTableDto Detail { get; set; } = new();
}

[Serializable]
public class WeComRawTableDto
{
    public List<WeComRawColumnDto> Columns { get; set; } = new();
    public List<WeComRawRowDto> Rows { get; set; } = new();
}

[Serializable]
public class WeComRawColumnDto
{
    /// <summary>两行表头的上一行；单行表头的列为空。</summary>
    public string? Group { get; set; }
    public string Name { get; set; } = null!;
}

[Serializable]
public class WeComRawRowDto
{
    public DateOnly Date { get; set; }
    /// <summary>与 Columns 一一对应。</summary>
    public List<WeComRawCellDto> Cells { get; set; } = new();
}

[Serializable]
public class WeComRawCellDto
{
    public string? Value { get; set; }
    /// <summary>文件给这一格的颜色含义；没有颜色为空。</summary>
    public WeComCellTone? Tone { get; set; }
    public string? Link { get; set; }
}

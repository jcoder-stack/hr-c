using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Import;

[Serializable]
public class ImportFormatsDto
{
    public List<ImportFormatDto> Formats { get; set; } = new();
    /// <summary>企微连接配完整且设了自动同步时间点时为这些时间点（HH:mm），打卡与四类审批每天自动同步；否则为空。</summary>
    public List<string> WeComAutoSyncTimes { get; set; } = new();
}

[Serializable]
public class ImportFormatDto
{
    public ImportKind Kind { get; set; }
    /// <summary>认文件的依据，如「sheet「排班表」含列：账号、开始日期、结束日期」；一种可能有几个版式。按版面读的文员表与弹性时长卡为空。</summary>
    public List<string> Expectations { get; set; } = new();
    public bool HasTemplate { get; set; }
    /// <summary>导入后要重算才进考勤结果。</summary>
    public bool AffectsCalculation { get; set; }
}

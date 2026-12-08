using System;

namespace JcStack.Attendance.Sync;

[Serializable]
public class WeComEmployeeSyncStateDto
{
    /// <summary>None 表示可以同步；否则是被挡住的原因。</summary>
    public EmployeeSyncBlock Block { get; set; }

    /// <summary>可同步时的起点与终点（当地日期）：周期范围，起点不早于开始同步日期，终点不晚于今天。</summary>
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }

    /// <summary>最近一次文件导入打卡的时间；「企微打卡记录」只来自文件，同步后不会更新。</summary>
    public DateTime? LastFileImportAtUtc { get; set; }

    /// <summary>这个人同步过的数据比他在本周期最新的日结果还新：同步之后没有重算成功，再点一次同步即可。人工核算员工没有日结果，不算。</summary>
    public bool RecalculationPending { get; set; }
}

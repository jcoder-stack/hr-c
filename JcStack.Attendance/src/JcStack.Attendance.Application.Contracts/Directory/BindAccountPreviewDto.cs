using System;
using System.Collections.Generic;
using JcStack.Attendance.Import;

namespace JcStack.Attendance.Directory;

/// <summary>绑定前的只读预览：让 HR 在真正写库前看清会补入哪些数据。</summary>
[Serializable]
public class BindAccountPreviewDto
{
    public string EmployeeName { get; set; } = null!;
    public string? ArchiveNo { get; set; }
    /// <summary>该员工当前已绑定的企微账号；与待绑定账号相同表示重新绑定，不同则绑定会被拒绝。</summary>
    public string? EmployeeCurrentAccount { get; set; }
    /// <summary>按种类的待补行数；打卡只计打卡明细，不含概况快照。</summary>
    public Dictionary<ImportKind, int> RowsByKind { get; set; } = new();
    public DateOnly? DataFrom { get; set; }
    public DateOnly? DataTo { get; set; }
    /// <summary>落在已封账周期、绑定后仍不会写入的暂存行数，口径同 <see cref="RowsByKind"/>。</summary>
    public int ClosedRows { get; set; }
}

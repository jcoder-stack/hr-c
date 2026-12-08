using System;
using JcStack.Attendance.Import;

namespace JcStack.Attendance.Directory;

/// <summary>待绑定账号涉及的一个原批次、一个导入种类的暂存行汇总。</summary>
[Serializable]
public class UnboundAccountBatchDto
{
    public Guid BatchId { get; set; }
    public string FileName { get; set; } = null!;
    public ImportKind Kind { get; set; }
    public int RowCount { get; set; }
}

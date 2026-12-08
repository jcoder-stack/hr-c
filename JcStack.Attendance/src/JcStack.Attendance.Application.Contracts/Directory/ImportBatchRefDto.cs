using System;
using JcStack.Attendance.Import;

namespace JcStack.Attendance.Directory;

/// <summary>指向一个导入批次，供 HR 按文件名认出是哪次导入。</summary>
[Serializable]
public class ImportBatchRefDto
{
    public Guid BatchId { get; set; }
    public string FileName { get; set; } = null!;
    public ImportKind Kind { get; set; }
}

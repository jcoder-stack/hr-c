using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Directory;

[Serializable]
public class UnbindAccountResultDto
{
    public string Account { get; set; } = null!;
    /// <summary>该员工的打卡与审批记录所在、状态为已导入的批次 Id（去重）；解绑后重新绑定另一账号会补入这些批次的暂存行。</summary>
    public List<Guid> AffectedBatchIds { get; set; } = new();
    /// <summary>与 <see cref="AffectedBatchIds"/> 同一组批次，带文件名与导入种类，按导入时间先后排列。</summary>
    public List<ImportBatchRefDto> AffectedBatches { get; set; } = new();
}

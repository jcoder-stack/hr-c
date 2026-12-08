using System;

namespace JcStack.Attendance.Schedule;

/// <summary>保存前预览用的规则草稿；<see cref="Id"/> 为空表示预览新建。</summary>
[Serializable]
public class PreviewAssignmentRuleDto : CreateUpdateAssignmentRuleDto
{
    public Guid? Id { get; set; }
}

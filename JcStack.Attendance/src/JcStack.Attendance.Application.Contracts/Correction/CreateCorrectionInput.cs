using System;
using System.Collections.Generic;
using Volo.Abp.Content;

namespace JcStack.Attendance.Correction;

/// <summary>新建纠正的 multipart 输入：DTO 字段 + 证明文件。</summary>
[Serializable]
public class CreateCorrectionInput : CreateCorrectionDto
{
    public List<IRemoteStreamContent>? Attachments { get; set; }
}

[Serializable]
public class RevokeCorrectionInput
{
    public string Reason { get; set; } = null!;
}

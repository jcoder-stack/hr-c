using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Import;

[Serializable]
public class GetImportBatchListInput : PagedResultRequestDto
{
    /// <summary>关键字，匹配导入文件名。</summary>
    public string? Filter { get; set; }
    public ImportKind? Kind { get; set; }
    /// <summary>批次来源；默认只看上传批次，为空时上传与接口同步都列出。</summary>
    public ImportBatchOrigin? Origin { get; set; } = ImportBatchOrigin.Upload;
}

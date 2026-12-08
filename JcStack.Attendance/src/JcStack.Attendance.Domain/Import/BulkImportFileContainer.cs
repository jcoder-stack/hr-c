using Volo.Abp.BlobStoring;

namespace JcStack.Attendance.Import;

/// <summary>批量导入上传的原始文件，任务结束即删；存储提供者由宿主配置（宿主默认存库）。</summary>
[BlobContainerName("attendance-bulk-imports")]
public class BulkImportFileContainer
{
}

using Volo.Abp.BlobStoring;

namespace JcStack.Attendance.Correction;

/// <summary>纠正记录证明文件的 Blob 容器；具体存储提供者由宿主配置（宿主默认存库）。</summary>
[BlobContainerName("attendance-corrections")]
public class CorrectionAttachmentContainer
{
}

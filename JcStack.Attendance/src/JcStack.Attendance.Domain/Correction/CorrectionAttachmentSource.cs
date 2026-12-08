using System.IO;

namespace JcStack.Attendance.Correction;

/// <summary>待保存的证明文件。领域层只认流与元数据，不依赖 HTTP 层的上传类型。</summary>
public sealed record CorrectionAttachmentSource(string FileName, string? ContentType, Stream Content);

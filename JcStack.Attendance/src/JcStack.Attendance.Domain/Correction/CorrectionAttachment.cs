using System;
using Volo.Abp;

namespace JcStack.Attendance.Correction;

/// <summary>纠正记录的证明文件。文件本身存 BlobStoring，这里只留元数据与哈希——事后追查要能看出附件有没有被换过。</summary>
public class CorrectionAttachment
{
    public virtual Guid Id { get; private set; }
    public virtual Guid CorrectionId { get; private set; }
    public virtual string FileName { get; private set; } = null!;
    public virtual string ContentType { get; private set; } = null!;
    public virtual long SizeBytes { get; private set; }
    public virtual string Sha256 { get; private set; } = null!;
    public virtual string BlobName { get; private set; } = null!;

    protected CorrectionAttachment() { }

    public CorrectionAttachment(Guid id, Guid correctionId, string fileName, string contentType, long sizeBytes, string sha256, string blobName)
    {
        Id = id;
        CorrectionId = correctionId;
        FileName = Check.NotNullOrWhiteSpace(fileName, nameof(fileName), AttendanceConsts.MaxFileNameLength);
        ContentType = Check.NotNullOrWhiteSpace(contentType, nameof(contentType), AttendanceConsts.MaxNameLength);
        SizeBytes = sizeBytes;
        Sha256 = Check.NotNullOrWhiteSpace(sha256, nameof(sha256), AttendanceConsts.MaxCodeLength);
        BlobName = Check.NotNullOrWhiteSpace(blobName, nameof(blobName), AttendanceConsts.MaxExternalRecordIdLength);
    }
}

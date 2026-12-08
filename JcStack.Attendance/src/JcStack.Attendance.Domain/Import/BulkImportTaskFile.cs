using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Import;

/// <summary>批量任务里上传的一个文件。内容在 BlobStoring 里，任务结束即删；这里只留识别结论与哈希。</summary>
public class BulkImportTaskFile : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid BulkImportTaskId { get; private set; }
    public virtual int UploadIndex { get; private set; }
    public virtual string FileName { get; private set; } = null!;
    public virtual string ContentHash { get; private set; } = null!;
    public virtual long Length { get; private set; }
    /// <summary>重复或超限的文件不存内容，为空。</summary>
    public virtual string? BlobName { get; private set; }
    /// <summary>预览识别之前为空。</summary>
    public virtual FileRecognition? Recognition { get; private set; }
    public virtual string? SheetNames { get; private set; }
    public virtual string? UnusedSheets { get; private set; }
    public virtual string? Message { get; private set; }

    protected BulkImportTaskFile() { }

    internal BulkImportTaskFile(Guid id, Guid? tenantId, Guid taskId, int uploadIndex, string fileName, string contentHash, long length, string? blobName) : base(id)
    {
        TenantId = tenantId; BulkImportTaskId = taskId; UploadIndex = uploadIndex;
        FileName = Check.NotNullOrWhiteSpace(fileName, nameof(fileName), AttendanceConsts.MaxFileNameLength);
        ContentHash = contentHash; Length = length; BlobName = blobName;
    }

    internal void SetRecognition(FileRecognition recognition, string? sheetNames, string? unusedSheets, string? message)
    {
        Recognition = recognition;
        SheetNames = TextClip.Clip(sheetNames, AttendanceConsts.MaxImportMessageLength);
        UnusedSheets = TextClip.Clip(unusedSheets, AttendanceConsts.MaxImportMessageLength);
        Message = TextClip.Clip(message, AttendanceConsts.MaxFailureMessageLength);
    }
}

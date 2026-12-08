using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Import;

/// <summary>预览里一个导入项的问题：解析失败的行（只存行号、企微记录 ID、账号与说明，不存姓名），或未映射的请假类型及行数。</summary>
public class BulkImportTaskIssue : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid BulkImportTaskId { get; private set; }
    public virtual Guid ItemId { get; private set; }
    public virtual BulkImportIssueKind Kind { get; private set; }
    public virtual int? RowNo { get; private set; }
    public virtual string? ExternalRecordId { get; private set; }
    public virtual string? Account { get; private set; }
    public virtual string Message { get; private set; } = null!;
    public virtual int Count { get; private set; }

    protected BulkImportTaskIssue() { }

    internal BulkImportTaskIssue(Guid id, Guid? tenantId, Guid taskId, Guid itemId, BulkImportIssueKind kind, int? rowNo, string? externalRecordId, string? account, string message, int count) : base(id)
    {
        TenantId = tenantId; BulkImportTaskId = taskId; ItemId = itemId; Kind = kind; RowNo = rowNo;
        ExternalRecordId = TextClip.Clip(externalRecordId, AttendanceConsts.MaxExternalRecordIdLength);
        Account = TextClip.Clip(account, AttendanceConsts.MaxCodeLength);
        Message = TextClip.Clip(message, AttendanceConsts.MaxImportMessageLength)!;
        Count = count;
    }
}

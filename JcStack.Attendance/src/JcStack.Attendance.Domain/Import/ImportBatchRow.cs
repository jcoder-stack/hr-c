using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Import;

public class ImportBatchRow : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid ImportBatchId { get; private set; }
    /// <summary>0 表示文件级信息（如时区警告）。</summary>
    public virtual int RowNo { get; private set; }
    public virtual ImportRowOutcome Outcome { get; private set; }
    public virtual string? ExternalRecordId { get; private set; }
    public virtual string? EmployeeExternalId { get; private set; }
    public virtual string Message { get; private set; } = null!;

    protected ImportBatchRow() { }

    public ImportBatchRow(Guid id, Guid? tenantId, Guid importBatchId, int rowNo, ImportRowOutcome outcome, string? externalRecordId, string? employeeExternalId, string message) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        ImportBatchId = importBatchId;
        RowNo = rowNo;
        Outcome = outcome;
        ExternalRecordId = Check.Length(externalRecordId, nameof(externalRecordId), AttendanceConsts.MaxExternalRecordIdLength);
        EmployeeExternalId = Check.Length(employeeExternalId, nameof(employeeExternalId), AttendanceConsts.MaxCodeLength);
        Message = Check.NotNullOrWhiteSpace(Truncate(message), nameof(message));
    }

    /// <summary>硬截断到上限时补一个省略号，避免尾部（可能正是「还有更多」的提示）被整段切掉，让人误以为名单是完整的。</summary>
    private static string Truncate(string message)
        => message.Length <= AttendanceConsts.MaxImportMessageLength
            ? message
            : message[..(AttendanceConsts.MaxImportMessageLength - 1)] + "…";
}

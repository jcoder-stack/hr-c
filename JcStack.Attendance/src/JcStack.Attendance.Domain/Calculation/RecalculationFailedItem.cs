using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Calculation;

public class RecalculationFailedItem : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid RunId { get; private set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual DateOnly Date { get; private set; }
    public virtual string ErrorCode { get; private set; } = null!;
    public virtual string Message { get; private set; } = null!;

    protected RecalculationFailedItem() { }

    public RecalculationFailedItem(Guid id, Guid? tenantId, Guid runId, Guid employeeId, DateOnly date, string errorCode, string message) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        RunId = runId; EmployeeId = employeeId; Date = date;
        ErrorCode = Check.NotNullOrWhiteSpace(errorCode, nameof(errorCode), AttendanceConsts.MaxWarningCodeLength);
        Message = message.Length > AttendanceConsts.MaxRemarkLength ? message[..AttendanceConsts.MaxRemarkLength] : message;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Calculation;

/// <summary>一次重算请求；进度由多个员工作业原子累加，聚合本身不在作业里加载。</summary>
public class RecalculationRun : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual DateOnly DateFrom { get; private set; }
    public virtual DateOnly DateTo { get; private set; }
    /// <summary>空 = 全员。</summary>
    public virtual List<Guid> EmployeeIds { get; private set; } = new();
    public virtual RecalculationRunStatus Status { get; private set; }
    public virtual int TotalDays { get; private set; }
    public virtual int Succeeded { get; private set; }
    public virtual int Failed { get; private set; }
    public virtual int Skipped { get; private set; }
    public virtual DateTime? StartedAtUtc { get; private set; }
    public virtual DateTime? CompletedAtUtc { get; private set; }
    public virtual string? AbandonReason { get; private set; }
    public virtual DateTime? AbandonedAtUtc { get; private set; }
    /// <summary>按人同步发起的重算；它只覆盖一个人，不算周期级重算。</summary>
    public virtual bool FromEmployeeSync { get; private set; }
    public virtual ICollection<RecalculationFailedItem> FailedItems { get; protected set; } = new List<RecalculationFailedItem>();

    protected RecalculationRun() { }

    public RecalculationRun(Guid id, Guid? tenantId, DateOnly from, DateOnly to, IReadOnlyList<Guid> employeeIds, int totalDays, bool fromEmployeeSync = false) : base(id)
    {
        FromEmployeeSync = fromEmployeeSync;
        TenantId = tenantId ?? TenantId;
        DateFrom = from; DateTo = to;
        EmployeeIds = employeeIds.Distinct().ToList();
        TotalDays = totalDays;
        Status = RecalculationRunStatus.Queued;
    }

    public virtual void Complete(DateTime nowUtc)
    {
        Status = Failed > 0 ? RecalculationRunStatus.CompletedWithErrors : RecalculationRunStatus.Completed;
        StartedAtUtc ??= nowUtc;
        CompletedAtUtc = nowUtc;
    }

    public virtual void Abandon(string reason, DateTime nowUtc)
    {
        if (Status != RecalculationRunStatus.Queued && Status != RecalculationRunStatus.Running)
            throw new BusinessException(AttendanceErrorCodes.RecalculationRunNotActive).WithData("RunId", Id);
        Status = RecalculationRunStatus.Abandoned;
        AbandonReason = Check.NotNullOrWhiteSpace(reason, nameof(reason), AttendanceConsts.MaxRemarkLength);
        AbandonedAtUtc = nowUtc;
    }
}

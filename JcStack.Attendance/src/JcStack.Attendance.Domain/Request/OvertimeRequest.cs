using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Request;

/// <summary>加班申请单：一人一天至多一张，由 HR 的加班申请明细表导入。它只是申请，计入月报的加班由加班核对定。</summary>
public class OvertimeRequest : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual DateOnly Date { get; private set; }
    /// <summary>相对加班日期 00:00 的开始时刻。</summary>
    public virtual TimeSpan StartTime { get; private set; }
    /// <summary>相对加班日期 00:00 的结束时刻，超过 24 小时表示到次日。</summary>
    public virtual TimeSpan EndTime { get; private set; }
    /// <summary>申请的加班时长；表里单独填写，不由起止时刻推算（全天加班要扣休息）。</summary>
    public virtual int StatedMinutes { get; private set; }
    public virtual string? Position { get; private set; }
    public virtual string? Output { get; private set; }
    public virtual string? Remark { get; private set; }
    public virtual Guid? ImportBatchId { get; private set; }

    protected OvertimeRequest() { }

    public OvertimeRequest(Guid id, Guid? tenantId, Guid employeeId, DateOnly date) : base(id)
    {
        TenantId = tenantId;
        EmployeeId = employeeId;
        Date = date;
    }

    /// <summary>写入申请内容；返回申请时长是否变了（变了的那一天已有的核对决定要作废）。</summary>
    public virtual bool SetDetails(TimeSpan startTime, TimeSpan endTime, int statedMinutes, string? position, string? output, string? remark, Guid? importBatchId)
    {
        if (startTime < TimeSpan.Zero || endTime <= startTime || endTime > TimeSpan.FromHours(48))
            throw new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid).WithData("Reason", "EndBeforeStart");
        var changed = StatedMinutes != statedMinutes;
        StartTime = startTime; EndTime = endTime;
        StatedMinutes = Check.Range(statedMinutes, nameof(statedMinutes), 1, 24 * 60);
        Position = Check.Length(position, nameof(position), AttendanceConsts.MaxShortTextLength);
        Output = Check.Length(output, nameof(output), AttendanceConsts.MaxRemarkLength);
        Remark = Check.Length(remark, nameof(remark), AttendanceConsts.MaxRemarkLength);
        ImportBatchId = importBatchId;
        return changed;
    }
}

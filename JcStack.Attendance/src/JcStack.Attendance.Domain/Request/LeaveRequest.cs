using System;
using Volo.Abp;

namespace JcStack.Attendance.Request;

public class LeaveRequest : ImportedRequestBase
{
    public virtual LeaveType LeaveType { get; private set; }
    public virtual string? Category { get; private set; }
    public virtual RequestGranularity Granularity { get; private set; }
    public virtual DateOnly DateFrom { get; private set; }
    public virtual DateOnly DateTo { get; private set; }
    public virtual DayPart? StartPart { get; private set; }
    public virtual DayPart? EndPart { get; private set; }
    public virtual DateTime? StartUtc { get; private set; }
    public virtual DateTime? EndUtc { get; private set; }
    /// <summary>企微时长原文及其数值化，仅供对账；有效时长由后续按班次重算。</summary>
    public virtual string StatedText { get; private set; } = null!;
    public virtual decimal StatedDuration { get; private set; }
    public virtual DurationUnit StatedUnit { get; private set; }

    protected LeaveRequest() { }
    public LeaveRequest(Guid id, Guid? tenantId, Guid employeeId, string externalRecordId, Guid? importBatchId) : base(id, tenantId, employeeId, externalRecordId, importBatchId) { }

    public virtual LeaveRequest SetDetails(LeaveType leaveType, string? category, RequestGranularity granularity, DateOnly dateFrom, DateOnly dateTo,
        DayPart? startPart, DayPart? endPart, DateTime? startUtc, DateTime? endUtc, string statedText, decimal statedDuration, DurationUnit statedUnit)
    {
        if (dateTo < dateFrom) throw new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid).WithData("Reason", "DateToBeforeDateFrom");
        if (granularity == RequestGranularity.Hourly && (startUtc == null || endUtc == null || endUtc <= startUtc))
            throw new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid).WithData("Reason", "HourlyRangeInvalid");
        if (granularity == RequestGranularity.HalfDay && (startPart == null || endPart == null))
            throw new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid).WithData("Reason", "HalfDayPartMissing");
        LeaveType = leaveType;
        Category = Check.Length(category, nameof(category), AttendanceConsts.MaxNameLength);
        Granularity = granularity;
        DateFrom = dateFrom; DateTo = dateTo;
        StartPart = startPart; EndPart = endPart;
        StartUtc = startUtc; EndUtc = endUtc;
        StatedText = Check.NotNullOrWhiteSpace(statedText, nameof(statedText), AttendanceConsts.MaxShortTextLength);
        StatedDuration = statedDuration; StatedUnit = statedUnit;
        return this;
    }
}

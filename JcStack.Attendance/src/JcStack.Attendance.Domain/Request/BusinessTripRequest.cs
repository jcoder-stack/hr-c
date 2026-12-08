using System;
using Volo.Abp;

namespace JcStack.Attendance.Request;

public class BusinessTripRequest : ImportedRequestBase
{
    public virtual DateOnly DateFrom { get; private set; }
    public virtual DateOnly DateTo { get; private set; }
    public virtual DayPart StartPart { get; private set; }
    public virtual DayPart EndPart { get; private set; }
    public virtual string? Destination { get; private set; }
    public virtual string StatedText { get; private set; } = null!;
    public virtual decimal StatedDuration { get; private set; }
    public virtual DurationUnit StatedUnit { get; private set; }

    protected BusinessTripRequest() { }
    public BusinessTripRequest(Guid id, Guid? tenantId, Guid employeeId, string externalRecordId, Guid? importBatchId) : base(id, tenantId, employeeId, externalRecordId, importBatchId) { }

    public virtual BusinessTripRequest SetDetails(DateOnly dateFrom, DateOnly dateTo, DayPart startPart, DayPart endPart, string? destination, string statedText, decimal statedDuration, DurationUnit statedUnit)
    {
        if (dateTo < dateFrom || (dateTo == dateFrom && endPart < startPart))
            throw new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid).WithData("Reason", "EndBeforeStart");
        DateFrom = dateFrom; DateTo = dateTo;
        StartPart = startPart; EndPart = endPart;
        Destination = Check.Length(destination, nameof(destination), AttendanceConsts.MaxRemarkLength);
        StatedText = Check.NotNullOrWhiteSpace(statedText, nameof(statedText), AttendanceConsts.MaxShortTextLength);
        StatedDuration = statedDuration; StatedUnit = statedUnit;
        return this;
    }
}

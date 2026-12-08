using System;
using Volo.Abp;

namespace JcStack.Attendance.Request;

public class OutingRequest : ImportedRequestBase
{
    public virtual DateOnly DateFrom { get; private set; }
    public virtual DateOnly DateTo { get; private set; }
    public virtual DateTime StartUtc { get; private set; }
    public virtual DateTime EndUtc { get; private set; }
    public virtual string? Location { get; private set; }
    public virtual string StatedText { get; private set; } = null!;
    public virtual decimal StatedDuration { get; private set; }
    public virtual DurationUnit StatedUnit { get; private set; }

    protected OutingRequest() { }
    public OutingRequest(Guid id, Guid? tenantId, Guid employeeId, string externalRecordId, Guid? importBatchId) : base(id, tenantId, employeeId, externalRecordId, importBatchId) { }

    public virtual OutingRequest SetDetails(DateOnly dateFrom, DateOnly dateTo, DateTime startUtc, DateTime endUtc, string? location, string statedText, decimal statedDuration, DurationUnit statedUnit)
    {
        if (endUtc <= startUtc) throw new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid).WithData("Reason", "EndBeforeStart");
        DateFrom = dateFrom; DateTo = dateTo;
        StartUtc = startUtc; EndUtc = endUtc;
        Location = Check.Length(location, nameof(location), AttendanceConsts.MaxRemarkLength);
        StatedText = Check.NotNullOrWhiteSpace(statedText, nameof(statedText), AttendanceConsts.MaxShortTextLength);
        StatedDuration = statedDuration; StatedUnit = statedUnit;
        return this;
    }
}

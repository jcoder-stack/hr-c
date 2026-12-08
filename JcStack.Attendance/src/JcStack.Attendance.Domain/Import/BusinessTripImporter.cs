using System;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Import;

public class BusinessTripImporter : ImportedRequestImporter<BusinessTripRow, BusinessTripRequest>
{
    public BusinessTripImporter(IBusinessTripRequestRepository repository) : base(repository) { }

    protected override (DateOnly From, DateOnly To) RangeOf(BusinessTripRow row) => (row.DateFrom, row.DateTo);

    protected override BusinessTripRequest NewEntity(Guid id, Guid employeeId, BusinessTripRow row, Guid batchId)
        => new(id, CurrentTenant.Id, employeeId, row.ExternalRecordId, batchId);

    protected override void Fill(BusinessTripRequest entity, BusinessTripRow row, TimeZoneInfo tz, ImportPlan<BusinessTripRequest> plan)
    {
        SetHead(entity, row.Head, tz);
        entity.SetDetails(row.DateFrom, row.DateTo, row.StartPart, row.EndPart, TextClip.Clip(Kept(row.Destination, entity.Destination, row.Head.FromApi), AttendanceConsts.MaxRemarkLength), row.StatedText, row.StatedDuration, row.StatedUnit);
    }

    protected override bool SameContent(BusinessTripRequest current, BusinessTripRow row, TimeZoneInfo tz)
        => current.DateFrom == row.DateFrom && current.StartPart == row.StartPart && current.DateTo == row.DateTo && current.EndPart == row.EndPart;

    protected override bool SameDetailText(BusinessTripRequest current, BusinessTripRow row) => SameText(row.Destination, current.Destination);
}

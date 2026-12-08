using System;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Import;

public class OutingImporter : ImportedRequestImporter<OutingRow, OutingRequest>
{
    public OutingImporter(IOutingRequestRepository repository) : base(repository) { }

    protected override (DateOnly From, DateOnly To) RangeOf(OutingRow row) => (DateOnly.FromDateTime(row.StartLocal), DateOnly.FromDateTime(row.EndLocal));

    protected override OutingRequest NewEntity(Guid id, Guid employeeId, OutingRow row, Guid batchId)
        => new(id, CurrentTenant.Id, employeeId, row.ExternalRecordId, batchId);

    protected override void Fill(OutingRequest entity, OutingRow row, TimeZoneInfo tz, ImportPlan<OutingRequest> plan)
    {
        SetHead(entity, row.Head, tz);
        entity.SetDetails(DateOnly.FromDateTime(row.StartLocal), DateOnly.FromDateTime(row.EndLocal), WeComTimeParser.ToUtc(row.StartLocal, tz), WeComTimeParser.ToUtc(row.EndLocal, tz),
            TextClip.Clip(Kept(row.Location, entity.Location, row.Head.FromApi), AttendanceConsts.MaxRemarkLength), row.StatedText, row.StatedDuration, row.StatedUnit);
    }

    protected override bool SameContent(OutingRequest current, OutingRow row, TimeZoneInfo tz)
        => current.StartUtc == WeComTimeParser.ToUtc(row.StartLocal, tz) && current.EndUtc == WeComTimeParser.ToUtc(row.EndLocal, tz);

    protected override bool SameDetailText(OutingRequest current, OutingRow row) => SameText(row.Location, current.Location);
}

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Import;

public class LeaveImporter : ImportedRequestImporter<LeaveRow, LeaveRequest>
{
    private readonly ILeaveTypeMapProvider _mapProvider;
    private IReadOnlyDictionary<string, LeaveType> _map = LeaveTypeMap.Default;

    public LeaveImporter(ILeaveRequestRepository repository, ILeaveTypeMapProvider mapProvider) : base(repository) => _mapProvider = mapProvider;

    protected override async Task PrepareAsync(ApprovalParseResult<LeaveRow> parsed, IReadOnlyDictionary<string, Guid> employeeIds, TimeZoneInfo tz, ImportPlan<LeaveRequest> plan)
        => _map = await _mapProvider.GetAsync();

    protected override string? Validate(LeaveRow row) => _map.ContainsKey(row.LeaveTypeText) ? null : $"请假类型未映射：{row.LeaveTypeText}";

    protected override (DateOnly From, DateOnly To) RangeOf(LeaveRow row) => (row.DateFrom, row.DateTo);

    protected override LeaveRequest NewEntity(Guid id, Guid employeeId, LeaveRow row, Guid batchId)
        => new(id, CurrentTenant.Id, employeeId, row.ExternalRecordId, batchId);

    protected override void Fill(LeaveRequest entity, LeaveRow row, TimeZoneInfo tz, ImportPlan<LeaveRequest> plan)
    {
        SetHead(entity, row.Head, tz);
        entity.SetDetails(_map[row.LeaveTypeText], TextClip.Clip(Kept(row.Category, entity.Category, row.Head.FromApi), AttendanceConsts.MaxNameLength), row.Granularity, row.DateFrom, row.DateTo, row.StartPart, row.EndPart,
            ToUtc(row.StartLocal, tz), ToUtc(row.EndLocal, tz), row.StatedText, row.StatedDuration, row.StatedUnit);
    }

    /// <summary>类型按映射后的值比：存的是映射结果，不是企微原文。</summary>
    protected override bool SameContent(LeaveRequest current, LeaveRow row, TimeZoneInfo tz)
        => _map.TryGetValue(row.LeaveTypeText, out var type) && current.LeaveType == type
            && current.Granularity == row.Granularity
            && current.DateFrom == row.DateFrom && current.DateTo == row.DateTo
            && current.StartPart == row.StartPart && current.EndPart == row.EndPart
            && current.StartUtc == ToUtc(row.StartLocal, tz) && current.EndUtc == ToUtc(row.EndLocal, tz)
            && current.StatedDuration == row.StatedDuration && current.StatedUnit == row.StatedUnit;

    protected override bool SameDetailText(LeaveRequest current, LeaveRow row) => SameText(row.Category, current.Category, AttendanceConsts.MaxNameLength);
}

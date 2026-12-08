using System;
using System.Linq;
using Riok.Mapperly.Abstractions;
using Volo.Abp.Mapperly;

namespace JcStack.Attendance.Policy;

[Mapper]
public partial class RequestPolicyToRequestPolicyDtoMapper : MapperBase<RequestPolicy, RequestPolicyDto>
{
    [MapperIgnoreSource(nameof(RequestPolicy.TenantId))]
    [MapperIgnoreSource(nameof(RequestPolicy.ConcurrencyStamp))]
    public override partial RequestPolicyDto Map(RequestPolicy source);

    [MapperIgnoreSource(nameof(RequestPolicy.TenantId))]
    [MapperIgnoreSource(nameof(RequestPolicy.ConcurrencyStamp))]
    public override partial void Map(RequestPolicy source, RequestPolicyDto destination);
}

[Mapper]
public partial class ShiftToShiftDtoMapper : MapperBase<Shift, ShiftDto>
{
    [MapperIgnoreSource(nameof(Shift.TenantId))]
    [MapperIgnoreSource(nameof(Shift.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(Shift.FirstSegmentStart))]
    [MapperIgnoreSource(nameof(Shift.LastSegmentEnd))]
    [MapperIgnoreSource(nameof(Shift.NetWorkMinutes))]
    [MapperIgnoreSource(nameof(Shift.OnSiteSpanMinutes))]
    [MapperIgnoreSource(nameof(Shift.Versions))]
    [MapperIgnoreTarget(nameof(ShiftDto.RecalculationSkipped))]
    [MapperIgnoreTarget(nameof(ShiftDto.Versions))]
    [MapperIgnoreTarget(nameof(ShiftDto.InUse))]
    public override partial ShiftDto Map(Shift source);

    [MapperIgnoreSource(nameof(Shift.TenantId))]
    [MapperIgnoreSource(nameof(Shift.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(Shift.FirstSegmentStart))]
    [MapperIgnoreSource(nameof(Shift.LastSegmentEnd))]
    [MapperIgnoreSource(nameof(Shift.NetWorkMinutes))]
    [MapperIgnoreSource(nameof(Shift.OnSiteSpanMinutes))]
    [MapperIgnoreSource(nameof(Shift.Versions))]
    [MapperIgnoreTarget(nameof(ShiftDto.RecalculationSkipped))]
    [MapperIgnoreTarget(nameof(ShiftDto.Versions))]
    [MapperIgnoreTarget(nameof(ShiftDto.InUse))]
    public override partial void Map(Shift source, ShiftDto destination);
    private ShiftRestBreakDto MapRestBreak(ShiftRestBreak source) => new() { Start = source.Start, End = source.End };
    private CheckInSegmentDto MapSegment(CheckInSegment source) => new() { Index = source.Index, Start = source.Start, End = source.End };
}

[Mapper]
public partial class HolidayCalendarToHolidayCalendarDtoMapper : MapperBase<HolidayCalendar, HolidayCalendarDto>
{
    [MapperIgnoreSource(nameof(HolidayCalendar.TenantId))]
    [MapperIgnoreSource(nameof(HolidayCalendar.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(HolidayCalendarDto.RecalculationSkipped))]
    [MapperIgnoreTarget(nameof(HolidayCalendarDto.StatutoryNotAdopted))]
    public override partial HolidayCalendarDto Map(HolidayCalendar source);

    [MapperIgnoreSource(nameof(HolidayCalendar.TenantId))]
    [MapperIgnoreSource(nameof(HolidayCalendar.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(HolidayCalendarDto.RecalculationSkipped))]
    [MapperIgnoreTarget(nameof(HolidayCalendarDto.StatutoryNotAdopted))]
    public override partial void Map(HolidayCalendar source, HolidayCalendarDto destination);
    private HolidayEntryDto MapEntry(HolidayEntry source)
        => new() { Date = source.Date, Type = source.Type, Description = source.Description, Source = source.Source };

    private DateOnly MapExclusion(HolidayExclusion source) => source.Date;
}

[Mapper]
public partial class AttendanceGroupToAttendanceGroupDtoMapper : MapperBase<AttendanceGroup, AttendanceGroupDto>
{
    [MapperIgnoreSource(nameof(AttendanceGroup.TenantId))]
    [MapperIgnoreSource(nameof(AttendanceGroup.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(AttendanceGroup.ReferencedShiftIds))]
    [MapperIgnoreSource(nameof(AttendanceGroup.ReferencedCalendarCodes))]
    [MapperIgnoreSource(nameof(AttendanceGroup.Versions))]
    [MapperIgnoreTarget(nameof(AttendanceGroupDto.RecalculationSkipped))]
    [MapperIgnoreTarget(nameof(AttendanceGroupDto.Versions))]
    public override partial AttendanceGroupDto Map(AttendanceGroup source);

    [MapperIgnoreSource(nameof(AttendanceGroup.TenantId))]
    [MapperIgnoreSource(nameof(AttendanceGroup.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(AttendanceGroup.ReferencedShiftIds))]
    [MapperIgnoreSource(nameof(AttendanceGroup.ReferencedCalendarCodes))]
    [MapperIgnoreSource(nameof(AttendanceGroup.Versions))]
    [MapperIgnoreTarget(nameof(AttendanceGroupDto.RecalculationSkipped))]
    [MapperIgnoreTarget(nameof(AttendanceGroupDto.Versions))]
    public override partial void Map(AttendanceGroup source, AttendanceGroupDto destination);

    private WorkPatternDto MapWorkPattern(WorkPattern source) => new()
    {
        Type = source.Type,
        ShiftId = source.ShiftId,
        RestDays = source.RestDays.ToList(),
        AltRestDays = source.AltRestDays.ToList(),
        Sequence = source.Sequence.ToList(),
        AnchorDate = source.AnchorDate,
        RotationWeeks = source.RotationWeeks
    };

    private ShiftMatchDto? MapShiftMatch(ShiftMatch? source) => source == null ? null : new ShiftMatchDto
    {
        Candidates = source.Candidates.Select(c => new ShiftMatchCandidateDto { ShiftId = c.ShiftId, WindowStart = c.WindowStart, WindowEnd = c.WindowEnd }).ToList()
    };

    private OvertimeRuleDto MapOvertimeRule(OvertimeRule source) => new()
    {
        Category = source.Category,
        Compensation = source.Compensation,
        Multiplier = source.Multiplier,
        RoundingMinutes = source.RoundingMinutes,
        RoundingMode = source.RoundingMode,
        DailyCapMinutes = source.DailyCapMinutes,
        MinimumMinutes = source.MinimumMinutes,
        RoundingToleranceMinutes = source.RoundingToleranceMinutes
    };
}

[Mapper]
public partial class RuleGroupMappingToRuleGroupMappingDtoMapper : MapperBase<RuleGroupMapping, RuleGroupMappingDto>
{
    [MapProperty(nameof(RuleGroupMapping.NameKey), nameof(RuleGroupMappingDto.Key))]
    [MapperIgnoreSource(nameof(RuleGroupMapping.TenantId))]
    [MapperIgnoreSource(nameof(RuleGroupMapping.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(RuleGroupMapping.ExtraProperties))]
    [MapperIgnoreTarget(nameof(RuleGroupMappingDto.AttendanceGroupName))]
    [MapperIgnoreTarget(nameof(RuleGroupMappingDto.RecalculationSkipped))]
    public override partial RuleGroupMappingDto Map(RuleGroupMapping source);

    [MapProperty(nameof(RuleGroupMapping.NameKey), nameof(RuleGroupMappingDto.Key))]
    [MapperIgnoreSource(nameof(RuleGroupMapping.TenantId))]
    [MapperIgnoreSource(nameof(RuleGroupMapping.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(RuleGroupMapping.ExtraProperties))]
    [MapperIgnoreTarget(nameof(RuleGroupMappingDto.AttendanceGroupName))]
    [MapperIgnoreTarget(nameof(RuleGroupMappingDto.RecalculationSkipped))]
    public override partial void Map(RuleGroupMapping source, RuleGroupMappingDto destination);
}

using Riok.Mapperly.Abstractions;
using Volo.Abp.Mapperly;

namespace JcStack.Attendance.Request;

[Mapper]
public partial class LeaveRequestToDtoMapper : MapperBase<LeaveRequest, LeaveRequestDto>
{
    [MapperIgnoreSource(nameof(LeaveRequest.TenantId))]
    [MapperIgnoreSource(nameof(LeaveRequest.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(LeaveRequestDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(LeaveRequestDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(LeaveRequestDto.CreatorName))]
    [MapperIgnoreTarget(nameof(LeaveRequestDto.ResolvedStartLocal))]
    [MapperIgnoreTarget(nameof(LeaveRequestDto.ResolvedEndLocal))]
    public override partial LeaveRequestDto Map(LeaveRequest source);

    [MapperIgnoreSource(nameof(LeaveRequest.TenantId))]
    [MapperIgnoreSource(nameof(LeaveRequest.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(LeaveRequestDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(LeaveRequestDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(LeaveRequestDto.CreatorName))]
    [MapperIgnoreTarget(nameof(LeaveRequestDto.ResolvedStartLocal))]
    [MapperIgnoreTarget(nameof(LeaveRequestDto.ResolvedEndLocal))]
    public override partial void Map(LeaveRequest source, LeaveRequestDto destination);
}

[Mapper]
public partial class OutingRequestToDtoMapper : MapperBase<OutingRequest, OutingRequestDto>
{
    [MapperIgnoreSource(nameof(OutingRequest.TenantId))]
    [MapperIgnoreSource(nameof(OutingRequest.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(OutingRequestDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(OutingRequestDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(OutingRequestDto.CreatorName))]
    public override partial OutingRequestDto Map(OutingRequest source);

    [MapperIgnoreSource(nameof(OutingRequest.TenantId))]
    [MapperIgnoreSource(nameof(OutingRequest.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(OutingRequestDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(OutingRequestDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(OutingRequestDto.CreatorName))]
    public override partial void Map(OutingRequest source, OutingRequestDto destination);
}

[Mapper]
public partial class BusinessTripRequestToDtoMapper : MapperBase<BusinessTripRequest, BusinessTripRequestDto>
{
    [MapperIgnoreSource(nameof(BusinessTripRequest.TenantId))]
    [MapperIgnoreSource(nameof(BusinessTripRequest.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(BusinessTripRequestDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(BusinessTripRequestDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(BusinessTripRequestDto.CreatorName))]
    [MapperIgnoreTarget(nameof(BusinessTripRequestDto.ResolvedStartLocal))]
    [MapperIgnoreTarget(nameof(BusinessTripRequestDto.ResolvedEndLocal))]
    public override partial BusinessTripRequestDto Map(BusinessTripRequest source);

    [MapperIgnoreSource(nameof(BusinessTripRequest.TenantId))]
    [MapperIgnoreSource(nameof(BusinessTripRequest.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(BusinessTripRequestDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(BusinessTripRequestDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(BusinessTripRequestDto.CreatorName))]
    [MapperIgnoreTarget(nameof(BusinessTripRequestDto.ResolvedStartLocal))]
    [MapperIgnoreTarget(nameof(BusinessTripRequestDto.ResolvedEndLocal))]
    public override partial void Map(BusinessTripRequest source, BusinessTripRequestDto destination);
}

[Mapper]
public partial class MakeupRequestToDtoMapper : MapperBase<MakeupRequest, MakeupRequestDto>
{
    [MapperIgnoreSource(nameof(MakeupRequest.TenantId))]
    [MapperIgnoreSource(nameof(MakeupRequest.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(MakeupRequestDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(MakeupRequestDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(MakeupRequestDto.CreatorName))]
    public override partial MakeupRequestDto Map(MakeupRequest source);

    [MapperIgnoreSource(nameof(MakeupRequest.TenantId))]
    [MapperIgnoreSource(nameof(MakeupRequest.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(MakeupRequestDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(MakeupRequestDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(MakeupRequestDto.CreatorName))]
    public override partial void Map(MakeupRequest source, MakeupRequestDto destination);
}

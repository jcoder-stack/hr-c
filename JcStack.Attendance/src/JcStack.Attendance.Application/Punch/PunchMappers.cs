using Riok.Mapperly.Abstractions;
using Volo.Abp.Mapperly;

namespace JcStack.Attendance.Punch;

[Mapper]
public partial class PunchRecordToPunchRecordDtoMapper : MapperBase<PunchRecord, PunchRecordDto>
{
    [MapperIgnoreSource(nameof(PunchRecord.TenantId))]
    [MapperIgnoreSource(nameof(PunchRecord.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(PunchRecord.CreationTime))]
    [MapperIgnoreSource(nameof(PunchRecord.CreatorId))]
    [MapperIgnoreSource(nameof(PunchRecord.LastModificationTime))]
    [MapperIgnoreSource(nameof(PunchRecord.LastModifierId))]
    [MapperIgnoreSource(nameof(PunchRecord.IsDeleted))]
    [MapperIgnoreSource(nameof(PunchRecord.DeleterId))]
    [MapperIgnoreSource(nameof(PunchRecord.DeletionTime))]
    [MapperIgnoreSource(nameof(PunchRecord.ExtraProperties))]
    [MapperIgnoreSource(nameof(PunchRecord.WeComSide))]
    [MapperIgnoreSource(nameof(PunchRecord.WeComMark))]
    [MapperIgnoreTarget(nameof(PunchRecordDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(PunchRecordDto.WeComAccount))]
    public override partial PunchRecordDto Map(PunchRecord source);

    [MapperIgnoreSource(nameof(PunchRecord.TenantId))]
    [MapperIgnoreSource(nameof(PunchRecord.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(PunchRecord.CreationTime))]
    [MapperIgnoreSource(nameof(PunchRecord.CreatorId))]
    [MapperIgnoreSource(nameof(PunchRecord.LastModificationTime))]
    [MapperIgnoreSource(nameof(PunchRecord.LastModifierId))]
    [MapperIgnoreSource(nameof(PunchRecord.IsDeleted))]
    [MapperIgnoreSource(nameof(PunchRecord.DeleterId))]
    [MapperIgnoreSource(nameof(PunchRecord.DeletionTime))]
    [MapperIgnoreSource(nameof(PunchRecord.ExtraProperties))]
    [MapperIgnoreSource(nameof(PunchRecord.WeComSide))]
    [MapperIgnoreSource(nameof(PunchRecord.WeComMark))]
    [MapperIgnoreTarget(nameof(PunchRecordDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(PunchRecordDto.WeComAccount))]
    public override partial void Map(PunchRecord source, PunchRecordDto destination);
}

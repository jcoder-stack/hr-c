using Riok.Mapperly.Abstractions;
using Volo.Abp.Mapperly;

namespace JcStack.Attendance.Calculation;

// AttendanceDay/RecalculationRun 未暴露审计字段给 DTO，用 MapperIgnoreSource 消除 Mapperly 的未映射告警
[Mapper]
public partial class AttendanceDayToAttendanceDayDtoMapper : MapperBase<AttendanceDay, AttendanceDayDto>
{
    [MapperIgnoreSource(nameof(AttendanceDay.TenantId))]
    [MapperIgnoreSource(nameof(AttendanceDay.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(AttendanceDay.CreationTime))]
    [MapperIgnoreSource(nameof(AttendanceDay.CreatorId))]
    [MapperIgnoreSource(nameof(AttendanceDay.LastModificationTime))]
    [MapperIgnoreSource(nameof(AttendanceDay.LastModifierId))]
    [MapperIgnoreSource(nameof(AttendanceDay.IsDeleted))]
    [MapperIgnoreSource(nameof(AttendanceDay.DeleterId))]
    [MapperIgnoreSource(nameof(AttendanceDay.DeletionTime))]
    [MapperIgnoreSource(nameof(AttendanceDay.ExtraProperties))]
    [MapperIgnoreSource(nameof(AttendanceDay.RawFigures))]
    [MapperIgnoreSource(nameof(AttendanceDay.HasRawFigures))]
    [MapperIgnoreSource(nameof(AttendanceDay.SettlementMode))]
    [MapperIgnoreSource(nameof(AttendanceDay.OvertimeDetail))]
    [MapNestedProperties(nameof(AttendanceDay.Figures))]
    public override partial AttendanceDayDto Map(AttendanceDay source);

    [MapperIgnoreSource(nameof(AttendanceDay.TenantId))]
    [MapperIgnoreSource(nameof(AttendanceDay.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(AttendanceDay.CreationTime))]
    [MapperIgnoreSource(nameof(AttendanceDay.CreatorId))]
    [MapperIgnoreSource(nameof(AttendanceDay.LastModificationTime))]
    [MapperIgnoreSource(nameof(AttendanceDay.LastModifierId))]
    [MapperIgnoreSource(nameof(AttendanceDay.IsDeleted))]
    [MapperIgnoreSource(nameof(AttendanceDay.DeleterId))]
    [MapperIgnoreSource(nameof(AttendanceDay.DeletionTime))]
    [MapperIgnoreSource(nameof(AttendanceDay.ExtraProperties))]
    [MapperIgnoreSource(nameof(AttendanceDay.RawFigures))]
    [MapperIgnoreSource(nameof(AttendanceDay.HasRawFigures))]
    [MapperIgnoreSource(nameof(AttendanceDay.SettlementMode))]
    [MapperIgnoreSource(nameof(AttendanceDay.OvertimeDetail))]
    [MapNestedProperties(nameof(AttendanceDay.Figures))]
    public override partial void Map(AttendanceDay source, AttendanceDayDto destination);
}

[Mapper]
public partial class RecalculationRunToRecalculationRunDtoMapper : MapperBase<RecalculationRun, RecalculationRunDto>
{
    [MapperIgnoreSource(nameof(RecalculationRun.TenantId))]
    [MapperIgnoreSource(nameof(RecalculationRun.FromEmployeeSync))]
    [MapperIgnoreSource(nameof(RecalculationRun.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(RecalculationRun.CreatorId))]
    [MapperIgnoreSource(nameof(RecalculationRun.LastModificationTime))]
    [MapperIgnoreSource(nameof(RecalculationRun.LastModifierId))]
    [MapperIgnoreSource(nameof(RecalculationRun.IsDeleted))]
    [MapperIgnoreSource(nameof(RecalculationRun.DeleterId))]
    [MapperIgnoreSource(nameof(RecalculationRun.DeletionTime))]
    [MapperIgnoreSource(nameof(RecalculationRun.ExtraProperties))]
    public override partial RecalculationRunDto Map(RecalculationRun source);

    [MapperIgnoreSource(nameof(RecalculationRun.TenantId))]
    [MapperIgnoreSource(nameof(RecalculationRun.FromEmployeeSync))]
    [MapperIgnoreSource(nameof(RecalculationRun.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(RecalculationRun.CreatorId))]
    [MapperIgnoreSource(nameof(RecalculationRun.LastModificationTime))]
    [MapperIgnoreSource(nameof(RecalculationRun.LastModifierId))]
    [MapperIgnoreSource(nameof(RecalculationRun.IsDeleted))]
    [MapperIgnoreSource(nameof(RecalculationRun.DeleterId))]
    [MapperIgnoreSource(nameof(RecalculationRun.DeletionTime))]
    [MapperIgnoreSource(nameof(RecalculationRun.ExtraProperties))]
    public override partial void Map(RecalculationRun source, RecalculationRunDto destination);

    [MapperIgnoreTarget(nameof(RecalculationFailedItemDto.EmployeeName))]
    [MapperIgnoreSource(nameof(RecalculationFailedItem.Id))]
    [MapperIgnoreSource(nameof(RecalculationFailedItem.TenantId))]
    [MapperIgnoreSource(nameof(RecalculationFailedItem.RunId))]
    private partial RecalculationFailedItemDto MapFailedItem(RecalculationFailedItem source);
}

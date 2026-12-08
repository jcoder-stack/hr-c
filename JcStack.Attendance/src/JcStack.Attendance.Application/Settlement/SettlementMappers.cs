using Riok.Mapperly.Abstractions;
using Volo.Abp.Mapperly;

namespace JcStack.Attendance.Settlement;

// AttendancePeriod 的多数字段与 PeriodDto 一一对应；PeriodWorkbenchDto 继承 PeriodDto，
// 工作台专属字段由 PeriodAppService 在调用本 Map(source, destination) 后补齐，不在此处映射。
[Mapper]
public partial class AttendancePeriodToPeriodDtoMapper : MapperBase<AttendancePeriod, PeriodDto>
{
    [MapperIgnoreSource(nameof(AttendancePeriod.TenantId))]
    [MapperIgnoreSource(nameof(AttendancePeriod.IsClosed))]
    [MapperIgnoreSource(nameof(AttendancePeriod.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(AttendancePeriod.CreationTime))]
    [MapperIgnoreSource(nameof(AttendancePeriod.CreatorId))]
    [MapperIgnoreSource(nameof(AttendancePeriod.LastModificationTime))]
    [MapperIgnoreSource(nameof(AttendancePeriod.LastModifierId))]
    [MapperIgnoreSource(nameof(AttendancePeriod.IsDeleted))]
    [MapperIgnoreSource(nameof(AttendancePeriod.DeleterId))]
    [MapperIgnoreSource(nameof(AttendancePeriod.DeletionTime))]
    [MapperIgnoreSource(nameof(AttendancePeriod.ExtraProperties))]
    [MapperIgnoreTarget(nameof(PeriodDto.ClosedByName))]
    [MapperIgnoreTarget(nameof(PeriodDto.ReopenedByName))]
    public override partial PeriodDto Map(AttendancePeriod source);

    [MapperIgnoreSource(nameof(AttendancePeriod.TenantId))]
    [MapperIgnoreSource(nameof(AttendancePeriod.IsClosed))]
    [MapperIgnoreSource(nameof(AttendancePeriod.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(AttendancePeriod.CreationTime))]
    [MapperIgnoreSource(nameof(AttendancePeriod.CreatorId))]
    [MapperIgnoreSource(nameof(AttendancePeriod.LastModificationTime))]
    [MapperIgnoreSource(nameof(AttendancePeriod.LastModifierId))]
    [MapperIgnoreSource(nameof(AttendancePeriod.IsDeleted))]
    [MapperIgnoreSource(nameof(AttendancePeriod.DeleterId))]
    [MapperIgnoreSource(nameof(AttendancePeriod.DeletionTime))]
    [MapperIgnoreSource(nameof(AttendancePeriod.ExtraProperties))]
    [MapperIgnoreTarget(nameof(PeriodDto.ClosedByName))]
    [MapperIgnoreTarget(nameof(PeriodDto.ReopenedByName))]
    public override partial void Map(AttendancePeriod source, PeriodDto destination);
}

// EmployeeNo/EmployeeName/WeComAccount/IsSnapshot/OffSchedulePunchDays/ReportFigures 不在聚合上，由应用服务补齐；部门名与考勤组名是汇总时写进聚合的快照，直接映射。
[Mapper]
public partial class EmployeePeriodSummaryToEmployeePeriodSummaryDtoMapper : MapperBase<EmployeePeriodSummary, EmployeePeriodSummaryDto>
{
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.TenantId))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.CreationTime))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.CreatorId))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.LastModificationTime))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.LastModifierId))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.IsDeleted))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.DeleterId))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.DeletionTime))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.ExtraProperties))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.EmployeeNo))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.IsSnapshot))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.OffSchedulePunchDays))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.ReportFigures))]
    [MapNestedProperties(nameof(EmployeePeriodSummary.Figures))]
    public override partial EmployeePeriodSummaryDto Map(EmployeePeriodSummary source);

    [MapperIgnoreSource(nameof(EmployeePeriodSummary.TenantId))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.CreationTime))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.CreatorId))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.LastModificationTime))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.LastModifierId))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.IsDeleted))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.DeleterId))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.DeletionTime))]
    [MapperIgnoreSource(nameof(EmployeePeriodSummary.ExtraProperties))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.EmployeeNo))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.IsSnapshot))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.OffSchedulePunchDays))]
    [MapperIgnoreTarget(nameof(EmployeePeriodSummaryDto.ReportFigures))]
    [MapNestedProperties(nameof(EmployeePeriodSummary.Figures))]
    public override partial void Map(EmployeePeriodSummary source, EmployeePeriodSummaryDto destination);

    private partial LeaveByTypeDto MapLeaveByType(SummaryLeaveByType source);
}

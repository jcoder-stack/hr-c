using Riok.Mapperly.Abstractions;
using Volo.Abp.Mapperly;

namespace JcStack.Attendance.Schedule;

// EmployeeAssignmentDto.EmployeeName/WeComAccount 源上不存在，由 EmployeeAssignmentAppService 用员工目录查出后补填。
[Mapper]
public partial class EmployeeAssignmentToEmployeeAssignmentDtoMapper : MapperBase<EmployeeAssignment, EmployeeAssignmentDto>
{
    [MapperIgnoreSource(nameof(EmployeeAssignment.TenantId))]
    [MapperIgnoreSource(nameof(EmployeeAssignment.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(EmployeeAssignment.ImportBatchId))]
    [MapperIgnoreTarget(nameof(EmployeeAssignmentDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(EmployeeAssignmentDto.WeComAccount))]
    public override partial EmployeeAssignmentDto Map(EmployeeAssignment source);

    [MapperIgnoreSource(nameof(EmployeeAssignment.TenantId))]
    [MapperIgnoreSource(nameof(EmployeeAssignment.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(EmployeeAssignment.ImportBatchId))]
    [MapperIgnoreTarget(nameof(EmployeeAssignmentDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(EmployeeAssignmentDto.WeComAccount))]
    public override partial void Map(EmployeeAssignment source, EmployeeAssignmentDto destination);
}

[Mapper]
public partial class AssignmentRuleToAssignmentRuleDtoMapper : MapperBase<AssignmentRule, AssignmentRuleDto>
{
    [MapperIgnoreSource(nameof(AssignmentRule.TenantId))]
    [MapperIgnoreSource(nameof(AssignmentRule.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(AssignmentRuleDto.LastExpansion))]
    [MapperIgnoreTarget(nameof(AssignmentRuleDto.TagName))]
    public override partial AssignmentRuleDto Map(AssignmentRule source);

    [MapperIgnoreSource(nameof(AssignmentRule.TenantId))]
    [MapperIgnoreSource(nameof(AssignmentRule.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(AssignmentRuleDto.LastExpansion))]
    [MapperIgnoreTarget(nameof(AssignmentRuleDto.TagName))]
    public override partial void Map(AssignmentRule source, AssignmentRuleDto destination);
}

// PlannedChangeDto 与 ExpansionOutcomeDto 上的姓名、工号、部门名与组名源上不存在，由 AssignmentRuleAppService 查出后补填。
[Mapper]
public partial class ExpansionOutcomeToExpansionOutcomeDtoMapper : MapperBase<ExpansionOutcome, ExpansionOutcomeDto>
{
    [MapperIgnoreSource(nameof(ExpansionOutcome.AffectedEmployeeIds))]
    [MapperIgnoreSource(nameof(ExpansionOutcome.EarliestEffectiveDate))]
    [MapperIgnoreSource(nameof(ExpansionOutcome.Changes))]
    [MapperIgnoreTarget(nameof(ExpansionOutcomeDto.Changes))]
    public override partial ExpansionOutcomeDto Map(ExpansionOutcome source);

    [MapperIgnoreSource(nameof(ExpansionOutcome.AffectedEmployeeIds))]
    [MapperIgnoreSource(nameof(ExpansionOutcome.EarliestEffectiveDate))]
    [MapperIgnoreSource(nameof(ExpansionOutcome.Changes))]
    [MapperIgnoreTarget(nameof(ExpansionOutcomeDto.Changes))]
    public override partial void Map(ExpansionOutcome source, ExpansionOutcomeDto destination);
}

[Mapper]
public partial class PlannedChangeToPlannedChangeDtoMapper : MapperBase<PlannedChange, PlannedChangeDto>
{
    [MapperIgnoreTarget(nameof(PlannedChangeDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.EmployeeNo))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.DepartmentName))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.FromGroupName))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.ToGroupName))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.ShadowedBy))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.ShadowedDays))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.ShadowedFully))]
    public override partial PlannedChangeDto Map(PlannedChange source);

    [MapperIgnoreTarget(nameof(PlannedChangeDto.EmployeeName))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.EmployeeNo))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.WeComAccount))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.DepartmentName))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.FromGroupName))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.ToGroupName))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.ShadowedBy))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.ShadowedDays))]
    [MapperIgnoreTarget(nameof(PlannedChangeDto.ShadowedFully))]
    public override partial void Map(PlannedChange source, PlannedChangeDto destination);
}

[Mapper]
public partial class ScheduleOverrideToScheduleOverrideDtoMapper : MapperBase<ScheduleOverride, ScheduleOverrideDto>
{
    [MapperIgnoreSource(nameof(ScheduleOverride.TenantId))]
    [MapperIgnoreSource(nameof(ScheduleOverride.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(ScheduleOverride.ImportBatchId))]
    public override partial ScheduleOverrideDto Map(ScheduleOverride source);

    [MapperIgnoreSource(nameof(ScheduleOverride.TenantId))]
    [MapperIgnoreSource(nameof(ScheduleOverride.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(ScheduleOverride.ImportBatchId))]
    public override partial void Map(ScheduleOverride source, ScheduleOverrideDto destination);
}

[Mapper]
public partial class EmployeeDayScheduleToEmployeeDayScheduleDtoMapper : MapperBase<EmployeeDaySchedule, EmployeeDayScheduleDto>
{
    [MapperIgnoreSource(nameof(EmployeeDaySchedule.TenantId))]
    [MapperIgnoreSource(nameof(EmployeeDaySchedule.ConcurrencyStamp))]
    public override partial EmployeeDayScheduleDto Map(EmployeeDaySchedule source);

    [MapperIgnoreSource(nameof(EmployeeDaySchedule.TenantId))]
    [MapperIgnoreSource(nameof(EmployeeDaySchedule.ConcurrencyStamp))]
    public override partial void Map(EmployeeDaySchedule source, EmployeeDayScheduleDto destination);
}

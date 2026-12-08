using Riok.Mapperly.Abstractions;
using Volo.Abp.Mapperly;

namespace JcStack.Attendance.Directory;

[Mapper]
public partial class DepartmentToDepartmentDtoMapper : MapperBase<Department, DepartmentDto>
{
    [MapperIgnoreSource(nameof(Department.TenantId))]
    [MapperIgnoreSource(nameof(Department.ConcurrencyStamp))]
    public override partial DepartmentDto Map(Department source);

    [MapperIgnoreSource(nameof(Department.TenantId))]
    [MapperIgnoreSource(nameof(Department.ConcurrencyStamp))]
    public override partial void Map(Department source, DepartmentDto destination);
}

[Mapper]
public partial class EmployeeTagToEmployeeTagDtoMapper : MapperBase<EmployeeTag, EmployeeTagDto>
{
    [MapperIgnoreSource(nameof(EmployeeTag.TenantId))]
    [MapperIgnoreSource(nameof(EmployeeTag.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(EmployeeTagDto.MemberCount))]
    [MapperIgnoreTarget(nameof(EmployeeTagDto.RuleCount))]
    public override partial EmployeeTagDto Map(EmployeeTag source);

    [MapperIgnoreSource(nameof(EmployeeTag.TenantId))]
    [MapperIgnoreSource(nameof(EmployeeTag.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(EmployeeTagDto.MemberCount))]
    [MapperIgnoreTarget(nameof(EmployeeTagDto.RuleCount))]
    public override partial void Map(EmployeeTag source, EmployeeTagDto destination);
}

[Mapper]
public partial class EmployeeToEmployeeDtoMapper : MapperBase<Employee, EmployeeDto>
{
    [MapperIgnoreSource(nameof(Employee.TenantId))]
    [MapperIgnoreSource(nameof(Employee.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(Employee.RosterSeenOn))]
    [MapperIgnoreSource(nameof(Employee.LastRosterMonth))]
    [MapperIgnoreSource(nameof(Employee.WeComGoneOn))]
    [MapperIgnoreSource(nameof(Employee.Departments))]
    [MapperIgnoreSource(nameof(Employee.FirstHireDate))]
    [MapperIgnoreSource(nameof(Employee.HireDates))]
    [MapperIgnoreSource(nameof(Employee.LeaveDates))]
    [MapperIgnoreSource(nameof(Employee.ActiveSpans))]
    [MapperIgnoreTarget(nameof(EmployeeDto.Departments))]
    [MapperIgnoreTarget(nameof(EmployeeDto.DepartmentName))]
    public override partial EmployeeDto Map(Employee source);

    [MapperIgnoreSource(nameof(Employee.TenantId))]
    [MapperIgnoreSource(nameof(Employee.ConcurrencyStamp))]
    [MapperIgnoreSource(nameof(Employee.RosterSeenOn))]
    [MapperIgnoreSource(nameof(Employee.LastRosterMonth))]
    [MapperIgnoreSource(nameof(Employee.WeComGoneOn))]
    [MapperIgnoreSource(nameof(Employee.Departments))]
    [MapperIgnoreSource(nameof(Employee.FirstHireDate))]
    [MapperIgnoreSource(nameof(Employee.HireDates))]
    [MapperIgnoreSource(nameof(Employee.LeaveDates))]
    [MapperIgnoreSource(nameof(Employee.ActiveSpans))]
    [MapperIgnoreTarget(nameof(EmployeeDto.Departments))]
    [MapperIgnoreTarget(nameof(EmployeeDto.DepartmentName))]
    public override partial void Map(Employee source, EmployeeDto destination);

    private EmploymentSpanDto MapSpan(EmploymentSpan source) => new() { HireDate = source.HireDate, LeaveDate = source.LeaveDate };

    private EmployeeExternalIdDto MapExternalId(EmployeeExternalId source) => new()
    {
        Provider = source.Provider,
        Value = source.Value,
        BindingSource = source.BindingSource,
        MatchedName = source.MatchedName,
        BoundAt = source.BoundAt
    };
}

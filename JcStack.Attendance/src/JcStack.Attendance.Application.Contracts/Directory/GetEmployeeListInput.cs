using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Directory;

[Serializable]
public class GetEmployeeListInput : PagedAndSortedResultRequestDto
{
    public string? Filter { get; set; }
    public Guid? DepartmentId { get; set; }
    public EmployeeStatus? Status { get; set; }
}

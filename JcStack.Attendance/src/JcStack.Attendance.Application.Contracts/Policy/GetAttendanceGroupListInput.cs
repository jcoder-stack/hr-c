using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Serializable]
public class GetAttendanceGroupListInput : PagedAndSortedResultRequestDto
{
    public string? Filter { get; set; }
    public bool? IsActive { get; set; }
}

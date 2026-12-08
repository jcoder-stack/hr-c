using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Serializable]
public class GetShiftListInput : PagedAndSortedResultRequestDto
{
    public string? Filter { get; set; }
}

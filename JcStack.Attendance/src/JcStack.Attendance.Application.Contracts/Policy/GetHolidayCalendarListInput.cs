using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Serializable]
public class GetHolidayCalendarListInput : PagedAndSortedResultRequestDto
{
    /// <summary>关键字，匹配日历编码或名称。</summary>
    public string? Filter { get; set; }
    public int? Year { get; set; }
    public string? Code { get; set; }
}

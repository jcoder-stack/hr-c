using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class GetScheduleOverrideListInput : PagedAndSortedResultRequestDto
{
    /// <summary>关键字，匹配员工姓名或工号；只命中员工范围的覆盖，部门与考勤组范围的覆盖按姓名工号无从命中。</summary>
    public string? Filter { get; set; }
    public ScheduleOverrideScope? Scope { get; set; }
    public Guid? TargetId { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
}

using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Punch;

/// <summary>打卡记录列表的查询条件。<see cref="PagedAndSortedResultRequestDto.Sorting"/> 只认 punchTimeUtc、kind、source、creationTime（可带 desc），其余值回落到默认序。</summary>
[Serializable]
public class GetPunchListInput : PagedAndSortedResultRequestDto
{
    /// <summary>关键字，匹配员工姓名或工号。</summary>
    public string? Filter { get; set; }
    public Guid? EmployeeId { get; set; }
    /// <summary>租户本地日期，含两端。</summary>
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
}

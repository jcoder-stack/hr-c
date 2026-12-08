using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

/// <summary>折算与零碎假勤的一页，另带满足筛选条件的去重员工数：工作台卡片按人数显示。</summary>
public class AdjustedRequestListResultDto : PagedResultDto<AdjustedRequestDto>
{
    public long EmployeeCount { get; set; }

    public AdjustedRequestListResultDto() { }

    public AdjustedRequestListResultDto(long totalCount, IReadOnlyList<AdjustedRequestDto> items, long employeeCount) : base(totalCount, items)
        => EmployeeCount = employeeCount;
}

using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

/// <summary>一页对比，另带两个页签各自待确认的单数：页签与工作台卡片显示。</summary>
public class LeaveComparisonListResultDto : PagedResultDto<LeaveComparisonDto>
{
    public int SingleDayPending { get; set; }
    public int CrossDayPending { get; set; }

    public LeaveComparisonListResultDto() { }

    public LeaveComparisonListResultDto(long totalCount, IReadOnlyList<LeaveComparisonDto> items, int singleDayPending, int crossDayPending) : base(totalCount, items)
    {
        SingleDayPending = singleDayPending;
        CrossDayPending = crossDayPending;
    }
}

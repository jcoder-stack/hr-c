using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

/// <summary>月度汇总的一页。</summary>
public class EmployeePeriodSummaryListResultDto : PagedResultDto<EmployeePeriodSummaryDto>
{
    public EmployeePeriodSummaryListResultDto() { }

    public EmployeePeriodSummaryListResultDto(long totalCount, IReadOnlyList<EmployeePeriodSummaryDto> items) : base(totalCount, items) { }
}

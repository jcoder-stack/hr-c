using System;
using System.Collections.Generic;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class EmployeePeriodViewDto
{
    public PeriodDto Period { get; set; } = null!;
    public EmployeePeriodSummaryDto Summary { get; set; } = null!;
    public bool IsSnapshot { get; set; }
    /// <summary>该员工当前的在职状态与入离职日期。逐日页据此判断整月零打卡的人是不是早已离职，
    /// 不必另发一次 GET employees/{id}——那个接口要员工权限，只有周期权限的人会 403。</summary>
    public EmploymentDto? Employment { get; set; }
    public List<EmployeePeriodDayDto> Days { get; set; } = new();
    /// <summary>这个周期的全部请假、外出、出差单（任何状态），包括落在没排班那几天的；逐日的 RequestDetails 只挂得上有排班的天。</summary>
    public List<PeriodDayRequestDto> Requests { get; set; } = new();
    public List<PeriodMakeupRequestDto> Makeups { get; set; } = new();
}

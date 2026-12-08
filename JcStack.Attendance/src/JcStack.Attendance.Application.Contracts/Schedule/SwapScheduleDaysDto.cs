using System;
using System.ComponentModel.DataAnnotations;

namespace JcStack.Attendance.Schedule;

/// <summary>调班：同一个人一天改上班、另一天改休息，两条例外排班一起写入。</summary>
[Serializable]
public class SwapScheduleDaysDto
{
    public Guid EmployeeId { get; set; }

    public DateOnly WorkDate { get; set; }

    /// <summary>上班日的班次；不给＝随考勤组，按上班日所在的组取工作日班次。</summary>
    public Guid? ShiftId { get; set; }

    public DateOnly RestDate { get; set; }

    [StringLength(AttendanceConsts.MaxRemarkLength)]
    public string? Reason { get; set; }
}

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace JcStack.Attendance.Correction;

[Serializable]
public class ConfirmDaysInput
{
    [Required] public Guid EmployeeId { get; set; }
    [Required] public string PeriodCode { get; set; } = null!;
    /// <summary>要确认的日期；不传或为空表示该周期内这个人全部可确认的日子。</summary>
    public List<DateOnly>? Dates { get; set; }
    [Required] public string Reason { get; set; } = null!;
}

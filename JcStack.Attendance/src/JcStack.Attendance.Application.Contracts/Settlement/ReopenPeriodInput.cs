using System;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class ReopenPeriodInput : ExtensibleObject
{
    // 不加 [Required]：空白理由要落到 AttendancePeriod.Reopen 的业务校验，抛 PeriodReasonRequired 而不是通用校验错误
    [StringLength(AttendanceConsts.MaxRemarkLength)]
    public string Reason { get; set; } = null!;
}

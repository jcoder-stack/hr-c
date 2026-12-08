using System.Collections.Generic;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Settlement;

/// <summary>四种计薪方式各自「算出勤的假别」；法定假口径各方式共用。未标注计薪方式的员工按月薪取。
/// 普工计时的周一至五另有一套（HR 普工计时表的实际出勤(周一至周五) 与 (周一至周六) 算的假不同），其余方式周一至五与整月同一套。</summary>
public sealed record AttendanceCreditRules(bool PublicHolidays, IReadOnlySet<LeaveType> Monthly, IReadOnlySet<LeaveType> GeneralHourly,
    IReadOnlySet<LeaveType> Hourly, IReadOnlySet<LeaveType> Piece, IReadOnlySet<LeaveType> GeneralHourlyWeekday)
{
    public AttendanceCreditRule For(PayType? payType) => payType switch
    {
        PayType.GeneralHourly => new(PublicHolidays, GeneralHourly, GeneralHourlyWeekday),
        PayType.Hourly => new(PublicHolidays, Hourly),
        PayType.Piece => new(PublicHolidays, Piece),
        _ => new(PublicHolidays, Monthly)
    };
}

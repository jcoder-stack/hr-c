namespace JcStack.Attendance.Settlement;

public enum IssueTrendMarkerKind
{
    /// <summary>考勤组的一版新规则从这天起生效。</summary>
    GroupRules = 0,
    /// <summary>组里用到的班次有一版新规则从这天起生效。</summary>
    ShiftRules = 1,
    /// <summary>组所用年度日历把这天定为调休上班。</summary>
    MakeupWorkday = 2,
    /// <summary>组所用年度日历把这天定为放假（法定、公司假或调休放假）。</summary>
    Holiday = 3,
    /// <summary>法定安排放假，组所用年度日历没有标这天。</summary>
    StatutoryRestNotInCalendar = 4
}

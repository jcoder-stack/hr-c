using System;

namespace JcStack.Attendance.Settlement;

/// <summary>文员考勤统计表里一格的符号，按表头上方的标记说明：事假 ⊙、调休 ◆、公假 ◇、法定节假日 ▲、司龄假 ◎、正常 /、旷工 ○、迟到 ∪、早退 ∩。一格可以有多个。</summary>
[Flags]
public enum ClerkMarks
{
    None = 0,
    PersonalLeave = 1,
    CompensatoryLeave = 2,
    PublicLeave = 4,
    Holiday = 8,
    SeniorityLeave = 16,
    Normal = 32,
    Absent = 64,
    Late = 128,
    EarlyLeave = 256
}

/// <summary>一线人员对账逐日差异的原因。</summary>
[Flags]
public enum FrontlineDayIssue
{
    None = 0,
    /// <summary>文员的正班小时与系统当天工作时长不同。</summary>
    Hours = 1,
    /// <summary>文员写事假，系统当天没有事假。</summary>
    PersonalLeave = 2,
    /// <summary>文员写司龄假或调休，系统当天没有请假。</summary>
    OtherLeave = 4,
    /// <summary>文员写法定节假日，系统当天不是节假日或休息日。</summary>
    Holiday = 8,
    /// <summary>文员写旷工系统没判，或系统判了旷工文员却记了正常出勤。</summary>
    Absent = 16,
    /// <summary>当天所在组统计加班：文员加班行与系统当天加班不同。</summary>
    Overtime = 32,
    /// <summary>文员的请假时长（正班时长减文员在岗小时）与系统当天各类请假之和不同，或文员请了假系统没有。</summary>
    LeaveDuration = 64,
    /// <summary>系统工作日有请假，文员没写请假符号：多半是文员漏记了假。</summary>
    ClerkLeaveMissing = 128
}

/// <summary>一线人员对账比哪些项：没勾的项不算差异，只因它对不上的天不列，月合计照显示但不算对不上。</summary>
[Flags]
public enum FrontlineCompareItems
{
    None = 0,
    /// <summary>正班行与系统正班；月合计正班总时长。</summary>
    RegularHours = 1,
    /// <summary>加班行与系统加班；月合计加班总时长。</summary>
    Overtime = 2,
    /// <summary>请假时长；月合计请假总时长。</summary>
    LeaveDuration = 4,
    /// <summary>假别（事假、假勤对不上）；月合计各假别逐项。</summary>
    LeaveType = 8,
    /// <summary>法定节假日 ▲ 对不上。</summary>
    Holiday = 16,
    /// <summary>旷工对不上。</summary>
    Absent = 32,
    /// <summary>月合计有正班小时的天数。</summary>
    WorkDays = 64,
    /// <summary>对账页第一次打开时勾上的项：工时（正班、加班）与请假时长。</summary>
    Default = RegularHours | Overtime | LeaveDuration,
    All = RegularHours | Overtime | LeaveDuration | LeaveType | Holiday | Absent | WorkDays
}

/// <summary>HR 对一天差异的处理。</summary>
public enum FrontlineDecision
{
    None = 0,
    /// <summary>以文员表为准，当天结果按文员那一格算。</summary>
    UseClerk = 1,
    /// <summary>以系统为准，数字不变。</summary>
    KeepSystem = 2
}

/// <summary>这一天为什么不能以文员表为准；页面照常显示差异，只能以系统为准或纠正系统。</summary>
public enum ClerkChoiceUnavailable
{
    None = 0,
    /// <summary>这一格没有系统能记的数字或符号：司龄假、公假、法定节假日、正常、只有迟到早退、空格、几种假混写等。</summary>
    Cell = 1,
    /// <summary>系统这天没有排班行（没有分配、取不到考勤组），核算不会生成这一天，要先排班。</summary>
    NoSchedule = 2,
    /// <summary>系统这天不是排班工作日，文员只写了旷工、事假或调休，没有正班小时。</summary>
    MarksOnOffDay = 3,
    /// <summary>系统这天不是排班工作日、文员记了正班小时，但本组取不到平时上班的班次，没法一并排上班。</summary>
    NoWorkdayShift = 4,
    /// <summary>系统这天不是排班工作日、文员记了正班小时，但 HR 已在排班里单独给这个人这天排过，不替 HR 改。</summary>
    ScheduleOverridden = 5,
    /// <summary>系统这天不是排班工作日、文员只记了加班行，所在组没开统计加班，没有可记的数。</summary>
    OvertimeNotCounted = 6,
    /// <summary>对账忽略加班，系统这天不是排班工作日、文员只记了加班行：这一格只有加班，没有可采用的正班。</summary>
    OvertimeIgnored = 7
}

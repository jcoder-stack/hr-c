using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

/// <summary>本周期到今天的排班异常人数：同一人多天、两类都有，只算 1。没排班有打卡只算待处理的天，已核对不改的另计。</summary>
[Serializable]
public class ScheduleAnomalySummaryDto
{
    public int People { get; set; }
    public int OffSchedulePeople { get; set; }
    /// <summary>有已核对不改的天的人数；同一人还有待处理的天时两边都算。</summary>
    public int OffScheduleReviewedPeople { get; set; }
    public int ShiftMismatchPeople { get; set; }
    public List<ScheduleAnomalyGroupDto> Groups { get; set; } = new();
}

/// <summary>某考勤组两类异常的人数与天数；<see cref="NoSchedule"/> 为真时是当天没有排班行的人。</summary>
[Serializable]
public class ScheduleAnomalyGroupDto
{
    public Guid? AttendanceGroupId { get; set; }
    public string? GroupName { get; set; }
    public bool NoSchedule { get; set; }
    public int OffSchedulePeople { get; set; }
    public int OffScheduleDays { get; set; }
    public int ShiftMismatchPeople { get; set; }
    public int ShiftMismatchDays { get; set; }
    public int People { get; set; }
}

public class GetScheduleAnomalyPeopleInput : PagedResultRequestDto
{
    public ScheduleAnomalyKind Kind { get; set; }
    /// <summary>姓名或企微账号。</summary>
    public string? Filter { get; set; }
    /// <summary>含下级部门。</summary>
    public Guid? DepartmentId { get; set; }
    public Guid? AttendanceGroupId { get; set; }
}

/// <summary>一个人在某一类排班异常里的全部日子。</summary>
[Serializable]
public class ScheduleAnomalyPersonDto
{
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string? WeComAccount { get; set; }
    public string? Departments { get; set; }
    public Guid? AttendanceGroupId { get; set; }
    public string? AttendanceGroupName { get; set; }
    public List<ScheduleAnomalyDayDto> Days { get; set; } = new();
}

[Serializable]
public class ScheduleAnomalyDayDto
{
    public DateOnly Date { get; set; }
    /// <summary>当天排班行的日类型；没有排班行为 null。</summary>
    public DayKind? ScheduleKind { get; set; }
    public string? ShiftName { get; set; }
    public List<DateTime> PunchTimesLocal { get; set; } = new();
    /// <summary>班次不符的天：哪张卡对不上、按排班原算的结果；没排班有打卡的天为空。</summary>
    public string? Verdict { get; set; }
}

/// <summary>「没排班有打卡」的一天：各日类型的人数、节日名与处理进度，均按人计。</summary>
[Serializable]
public class OffScheduleDateDto
{
    public DateOnly Date { get; set; }
    public List<OffScheduleKindCountDto> Kinds { get; set; } = new();
    /// <summary>当天各人排班所用日历条目的描述；各人对应的条目不同或都没有时为 null。</summary>
    public string? HolidayName { get; set; }
    public int Pending { get; set; }
    public int Reviewed { get; set; }
}

[Serializable]
public class OffScheduleKindCountDto
{
    /// <summary>null 表示当天没有排班行。</summary>
    public DayKind? Kind { get; set; }
    public int People { get; set; }
}

public class GetOffScheduleDayInput : PagedResultRequestDto
{
    public DateOnly Date { get; set; }
    /// <summary>姓名或企微账号。</summary>
    public string? Filter { get; set; }
    /// <summary>含下级部门。</summary>
    public Guid? DepartmentId { get; set; }
    public Guid? AttendanceGroupId { get; set; }
    public OffScheduleStatus? Status { get; set; }
}

/// <summary>某人在某一天没排上班却打了卡。</summary>
[Serializable]
public class OffScheduleDayRowDto
{
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string? WeComAccount { get; set; }
    public string? Departments { get; set; }
    /// <summary>当天排班行上的考勤组；没有排班行时为 null。</summary>
    public Guid? AttendanceGroupId { get; set; }
    public string? AttendanceGroupName { get; set; }
    /// <summary>null 表示当天没有排班行。</summary>
    public DayKind? ScheduleKind { get; set; }
    /// <summary>没排上班的那几张卡，租户本地时间，升序。</summary>
    public List<DateTime> PunchTimesLocal { get; set; } = new();
    /// <summary>仅当核对记录与当前打卡一致时给出；为 null 即待处理。</summary>
    public OffScheduleReviewDto? Review { get; set; }
}

[Serializable]
public class OffScheduleReviewDto
{
    public OffScheduleReason Reason { get; set; }
    public string? Note { get; set; }
    public string? ReviewerName { get; set; }
    /// <summary>标记的时刻（UTC）。</summary>
    public DateTime ReviewedAt { get; set; }
}

/// <summary>把若干人天标为已核对不改；不在当前「没排班有打卡」名单里的条目跳过。</summary>
[Serializable]
public class MarkOffScheduleReviewedInput
{
    [Required, MinLength(1), MaxLength(500)]
    public List<EmployeeDateDto> Items { get; set; } = new();

    /// <summary>必须由 HR 选定，不给默认原因。</summary>
    [Required, EnumDataType(typeof(OffScheduleReason))]
    public OffScheduleReason? Reason { get; set; }

    [StringLength(AttendanceConsts.MaxRemarkLength)]
    public string? Note { get; set; }
}

[Serializable]
public class EmployeeDateDto
{
    public Guid EmployeeId { get; set; }
    public DateOnly Date { get; set; }
}

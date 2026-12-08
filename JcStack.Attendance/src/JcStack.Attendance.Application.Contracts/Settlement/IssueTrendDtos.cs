using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;

namespace JcStack.Attendance.Settlement;

/// <summary>周期的异常分析：按人天给出，去重人数、集中、反复、迟到分档都在前端由 <see cref="Rows"/> 按所选类型算。</summary>
public class IssueTrendDto
{
    public string PeriodCode { get; set; } = default!;
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    /// <summary>周期没结束时数字截到昨天；已结束为空。</summary>
    public DateOnly? AsOf { get; set; }
    public List<IssueTrendRowDto> Rows { get; set; } = new();
    /// <summary>应出勤人数：系统核算的工作日。</summary>
    public List<IssueTrendScheduledDto> Scheduled { get; set; } = new();
    public List<IssueTrendFactDto> Facts { get; set; } = new();
    public List<IssueTrendCalendarDto> Calendar { get; set; } = new();
    public List<IssueTrendSilentDto> Silent { get; set; } = new();
    /// <summary>上一个周期没有日结果时为空，不等于 0。</summary>
    public IssueTrendPreviousDto? Previous { get; set; }
    public List<IssueTrendNameDto> Groups { get; set; } = new();
    public List<IssueTrendNameDto> Shifts { get; set; } = new();
    public List<IssueTrendEmployeeDto> Employees { get; set; } = new();
}

public class IssueTrendRowDto
{
    public Guid EmployeeId { get; set; }
    public DateOnly Date { get; set; }
    public Guid? AttendanceGroupId { get; set; }
    public Guid? ShiftId { get; set; }
    public AttendanceIssueFlags Flags { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyLeaveMinutes { get; set; }
    public int AbsentMinutes { get; set; }
}

public class IssueTrendScheduledDto
{
    public DateOnly Date { get; set; }
    public Guid? AttendanceGroupId { get; set; }
    public Guid? ShiftId { get; set; }
    public int Employees { get; set; }
}

/// <summary>集中的异常当天的一条事实；字段含义随 <see cref="Kind"/>，文案由界面写。</summary>
public class IssueTrendFactDto
{
    public DateOnly Date { get; set; }
    public Guid? AttendanceGroupId { get; set; }
    public Guid? ShiftId { get; set; }
    public IssueAnalysisType Type { get; set; }
    public IssueFactKind Kind { get; set; }
    public int? Count { get; set; }
    /// <summary>日历名或班次名。</summary>
    public string? Name { get; set; }
    /// <summary>当天打了卡的人的打卡次数中位数。</summary>
    public decimal? PunchCount { get; set; }
    /// <summary>同组同班次其他工作日的打卡次数中位数。</summary>
    public decimal? UsualPunchCount { get; set; }
    public List<IssueTrendMissingPunchDto> MissingPunches { get; set; } = new();
}

public class IssueTrendMissingPunchDto
{
    public int SegmentIndex { get; set; }
    public bool IsCheckOut { get; set; }
}

/// <summary>某组所用年度日历在这天的安排。</summary>
public class IssueTrendCalendarDto
{
    public DateOnly Date { get; set; }
    public Guid AttendanceGroupId { get; set; }
    public bool IsWorkday { get; set; }
    public string? Name { get; set; }
}

/// <summary>周期内有旷工、没有一张卡、没有任何单据时长的人。</summary>
public class IssueTrendSilentDto
{
    public Guid EmployeeId { get; set; }
    public int AbsentDays { get; set; }
    /// <summary>最后一张卡的时刻（UTC），不限本周期；从没打过卡为空。</summary>
    public DateTime? LastPunchTimeUtc { get; set; }
    public bool HasWeComAccount { get; set; }
    /// <summary>没绑账号时，待绑定账号里见过同一姓名。</summary>
    public bool HasSameNameUnboundAccount { get; set; }
    /// <summary>是否在最近一次在职花名册里；从未导入过花名册为空。</summary>
    public bool? InLatestRoster { get; set; }
    /// <summary>企微日报里没有这个人：中断了，或从来没有。</summary>
    public bool WeComReportMissing { get; set; }
    /// <summary>从哪天起没有，可能早于本期；<see cref="WeComReportMissing"/> 为真而这里为空表示一直没有。</summary>
    public DateOnly? WeComReportMissingFrom { get; set; }
}

/// <summary>上一个周期同样天数内的人数（去重）。</summary>
public class IssueTrendPreviousDto
{
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public int Absent { get; set; }
    public int MissingPunch { get; set; }
    public int Late { get; set; }
    public int EarlyLeave { get; set; }
    public int ShiftMismatch { get; set; }
}

public class IssueTrendNameDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = default!;
}

public class IssueTrendEmployeeDto
{
    public Guid Id { get; set; }
    public string? EmployeeNo { get; set; }
    public string Name { get; set; } = default!;
    public string? DepartmentName { get; set; }
}

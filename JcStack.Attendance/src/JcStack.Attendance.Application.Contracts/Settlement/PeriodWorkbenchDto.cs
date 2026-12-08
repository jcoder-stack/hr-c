using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Import;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class PeriodWorkbenchDto : PeriodDto
{
    /// <summary>本周期各导入种类的数据齐备度；每个进核算的 <see cref="ImportKind"/> 都有一项。</summary>
    public List<ImportCoverageDto> ImportCoverage { get; set; } = new();
    public Guid? LastRunId { get; set; }
    public RecalculationRunStatus? LastRunStatus { get; set; }
    public int LastRunSucceeded { get; set; }
    public int LastRunFailed { get; set; }
    public int LastRunSkipped { get; set; }
    public int LastRunTotalDays { get; set; }
    public int ScheduledWorkdays { get; set; }
    /// <summary>周期内有工作日排班的员工数（去重），现算而非来自巡检快照。</summary>
    public int ScheduledEmployees { get; set; }
    public int UncalculatedDays { get; set; }
    /// <summary>最近一次巡检的时间；为空表示尚未巡检过，计数全为 0。</summary>
    public DateTime? InspectedAtUtc { get; set; }
    /// <summary>该次巡检的排班探测失败，ScheduleBlocked / ScheduleStale 计数不完整。</summary>
    public bool InspectionProbeFailed { get; set; }
    public int IssueDays { get; set; }
    /// <summary>按异常类型统计涉及的员工数（去重）。一人可能命中多类，各值之和可能大于 <see cref="IssueEmployees"/>。</summary>
    public Dictionary<AttendanceIssueFlags, int> IssueTypeCounts { get; set; } = new();
    /// <summary>异常日涉及的员工数（去重）。</summary>
    public int IssueEmployees { get; set; }
    /// <summary>考勤配置最近一次变更的时间；为空表示还没有任何配置。</summary>
    public DateTime? ConfigChangedAtUtc { get; set; }
    /// <summary>配置在上次重算之后又改过，核算结果可能已经过时。</summary>
    public bool ConfigChangedSinceLastRun { get; set; }
    /// <summary>周期内有导入或回滚发生在上次重算之后，核算结果可能已经过时。</summary>
    public bool ImportedSinceLastRun { get; set; }
    public Dictionary<SetupIssueType, int> SetupIssues { get; set; } = new();
    /// <summary>周期里已经开始、还没导入花名册的月份（月首日）。有值时入职与离职沿用上一份花名册，数字是临时的，也不能封账。</summary>
    public List<DateOnly> RosterMissingMonths { get; set; } = new();
}

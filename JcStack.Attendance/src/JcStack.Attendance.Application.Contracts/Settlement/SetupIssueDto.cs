using System;
using System.Collections.Generic;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class SetupIssueDto
{
    public SetupIssueType Type { get; set; }
    /// <summary>仅 UnboundAccountSkipped 与没绑员工的 ContactNotOnRoster 为 null：这两类报的是企微账号，还没有绑到员工。</summary>
    public Guid? EmployeeId { get; set; }
    public string? EmployeeNo { get; set; }
    /// <summary>仅 UnboundAccountSkipped 与没绑员工的 ContactNotOnRoster 为 null，姓名见 <see cref="SeenNames"/>。</summary>
    public string? EmployeeName { get; set; }
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
    public string? ExternalGroupName { get; set; }
    public bool HasPunches { get; set; }
    public bool HasRequests { get; set; }
    /// <summary>LeaveToConfirm：GapFrom 是暂定离职日期，GapTo 是发现日。</summary>
    public DateOnly? GapFrom { get; set; }
    public DateOnly? GapTo { get; set; }
    public int MissingDays { get; set; }
    /// <summary>巡检给出的原因码，按本地化资源翻成一句人话；ScheduleBlocked / ScheduleStale 用探针的错误码，NoAssignment / LeftWithoutLeaveDate 用固定的原因码。</summary>
    public string? ErrorCode { get; set; }
    /// <summary>仅 ScheduleBlocked / ScheduleStale 部分场景有值：错误码附带的定位信息（如被删的班次 Id、变化的字段名），
    /// 组级故障常常是几十上百行同质的 ErrorCode，没有它只能回服务端日志定位。</summary>
    public string? Detail { get; set; }
    /// <summary>AssignmentRuleMismatch / UnknownRuleName / IgnoredRuleName：该段在企微导出里观测到的所属规则名（花名册不一致行多条时用「、」连接）；RuleConflict：冲突规则所挂的部门或标签，多个用「、」连接。</summary>
    public string? RuleName { get; set; }
    /// <summary>AssignmentRuleMismatch：该段内系统里实际生效分配的考勤组名，来源为花名册时是花名册分配的组；RuleConflict：冲突规则指向的考勤组名。多组时用「、」连接。</summary>
    public string? AssignedGroupName { get; set; }
    /// <summary>AssignmentRuleMismatch：与企微所属规则不一致的那条分配的来源。来源为花名册时以企微为准、请核对花名册；其他来源时提示核对系统分配。</summary>
    public AssignmentSource? AssignedSource { get; set; }
    /// <summary>仅 RosterGroupUnmatched 有值：该月花名册写的考勤组原文，拿不到（不是员工最后出现的花名册月份）时为 null。</summary>
    public string? RosterGroupName { get; set; }
    /// <summary>同根因折叠成一行后，该行覆盖的连续日期段数；仅 ScheduleBlocked / ScheduleStale 行可能大于 1。</summary>
    public int Segments { get; set; }
    /// <summary>仅 RuleConflict 有值：该段里僵持不下的每一条规则，供界面写明冲突双方并给出「让一条优先」的动作。</summary>
    public List<ConflictingRuleDto> ConflictingRules { get; set; } = new();
    /// <summary>UnboundAccountSkipped 与没绑员工的 ContactNotOnRoster 有值：这个账号暂存行里见过的姓名，供 HR 判断该绑给谁。</summary>
    public List<string> SeenNames { get; set; } = new();
    /// <summary>仅 UnboundAccountSkipped 有值：该账号在本期数据日期范围内还压着多少行暂存数据。</summary>
    public int PendingRowCount { get; set; }
}

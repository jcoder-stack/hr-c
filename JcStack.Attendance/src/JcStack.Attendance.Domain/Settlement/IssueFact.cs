using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Settlement;

/// <summary>集中的异常的一行：同一天、同一考勤组、同一班次、同一类异常。</summary>
public sealed record IssueCluster(DateOnly Date, Guid? AttendanceGroupId, Guid? ShiftId, IssueAnalysisType Type);

/// <summary>该打没打的一张卡。</summary>
public sealed record MissingPunchSlot(int SegmentIndex, bool IsCheckOut);

/// <param name="Count">涉及的人数；与人数无关的事实为空。</param>
/// <param name="Name">日历名、班次名。</param>
/// <param name="PunchCount">当天打了卡的人的打卡次数中位数。</param>
/// <param name="UsualPunchCount">同组同班次其他工作日的打卡次数中位数。</param>
public sealed record IssueFact(IssueCluster Cluster, IssueFactKind Kind, int? Count = null, string? Name = null,
    decimal? PunchCount = null, decimal? UsualPunchCount = null, IReadOnlyList<MissingPunchSlot>? MissingPunches = null);

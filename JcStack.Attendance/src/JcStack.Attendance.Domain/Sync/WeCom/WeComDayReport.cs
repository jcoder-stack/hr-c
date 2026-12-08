using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Sync;

/// <summary>日报里的一类异常（迟到、早退、缺卡等）；<paramref name="Exception"/> 是企微的异常类型编码。</summary>
public sealed record WeComDayReportException(int Exception, int Count, int Duration);

/// <summary>
/// 日报里的一条假勤项（请假、补卡、出差、外出等）；<paramref name="Type"/> 是企微的假勤类型编码，
/// <paramref name="ByHours"/> 为 true 表示该项按小时计（企微 time_type = 1），否则按天。
/// </summary>
public sealed record WeComDayReportSpItem(int Type, string Name, int Count, int Duration, bool ByHours);

/// <summary>
/// 企微日报里的一天。<paramref name="EarliestTime"/>、<paramref name="LatestTime"/> 是当天零点起算的秒数，
/// 当天没有打卡时为 null；时长类字段均为秒。
/// </summary>
public sealed record WeComDayReport(
    DateTime Date,
    string GroupName,
    string ScheduleName,
    int DayType,
    IReadOnlyList<WeComShiftSegment> Segments,
    int CheckinCount,
    int RegularWorkSec,
    int StandardWorkSec,
    int? EarliestTime,
    int? LatestTime,
    IReadOnlyList<WeComDayReportException> Exceptions,
    int OvertimeSec,
    IReadOnlyList<WeComDayReportSpItem> SpItems);

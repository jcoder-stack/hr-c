using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Periods;

namespace JcStack.Attendance.Correction.BulkExcuse;

/// <summary>生效值旷工分钟大于 0 的一天，只取判定与导出要的几个值。</summary>
public sealed record AbsentDaySource(Guid EmployeeId, DateOnly Date, Guid? AttendanceGroupId, Guid? ShiftId, DayFigures Figures);

/// <param name="Corrections">生效中的纠正。</param>
/// <param name="Today">今天及以后的天不列（下班卡可能只是还没打）；为空表示不按日期截。</param>
public sealed record AbsentDayInput(IReadOnlyCollection<AbsentDaySource> Days, IReadOnlyCollection<AttendanceCorrection> Corrections, IReadOnlyList<ClosedRange> Closed, DateOnly? Today = null);

/// <param name="Listed">要列出的旷工日。</param>
/// <param name="Concluded">HR 已下过结论的日子；导入时分辨跳过原因用：豁免过的天生效值已不旷工，但原因是「已下过结论」。</param>
public sealed record AbsentDayFinding(List<AbsentDaySource> Listed, IReadOnlySet<(Guid EmployeeId, DateOnly Date)> Concluded)
{
    /// <summary>还旷工、但 HR 已下过结论（确认无误、以文员为准等）而不列的天；核算异常里仍算旷工，两份表对数时要用。</summary>
    public IReadOnlyList<AbsentDaySource> ConcludedAbsent { get; init; } = Array.Empty<AbsentDaySource>();

    /// <summary>今天还旷工、没过完而不列的天。</summary>
    public IReadOnlyList<AbsentDaySource> Today { get; init; } = Array.Empty<AbsentDaySource>();

    public static AbsentDayFinding None => new(new List<AbsentDaySource>(), new HashSet<(Guid, DateOnly)>());
}

/// <summary>批量豁免旷工要列出的日子：旷工、未封账、HR 还没下过结论（<see cref="ConcludedCorrections"/>）。</summary>
public static class AbsentDays
{
    public static AbsentDayFinding Judge(AbsentDayInput input)
    {
        var concluded = ConcludedCorrections.Days(input.Corrections);
        var absent = input.Days.Where(d => d.Figures.AbsentMinutes > 0 && !input.Closed.Covers(d.Date)).ToList();
        var open = absent.Where(d => !concluded.Contains((d.EmployeeId, d.Date))).ToList();
        bool Ended(AbsentDaySource d) => input.Today is not { } today || d.Date < today;
        var listed = open.Where(Ended).OrderBy(d => d.Date).ThenBy(d => d.EmployeeId).ToList();
        return new AbsentDayFinding(listed, concluded)
        {
            ConcludedAbsent = absent.Where(d => concluded.Contains((d.EmployeeId, d.Date))).ToList(),
            Today = open.Where(d => !Ended(d)).ToList()
        };
    }
}

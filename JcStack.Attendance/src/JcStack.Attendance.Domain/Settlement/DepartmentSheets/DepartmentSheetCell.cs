using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Settlement;

/// <summary>这天这个人与公司的关系，决定格子要不要看日结果。照 HR 表的写法，「未入职」「离职」只在挨着在职那一天写一次，其余不在职的天留空。</summary>
public enum DepartmentSheetDayState
{
    Employed = 0,
    NotHiredYet = 1,
    Left = 2,
    /// <summary>人工核算：没有日结果，格子留空由 HR 填。</summary>
    Manual = 3,
    /// <summary>不在职，也不挨着入职、离职的那一天：留空。</summary>
    NotEmployed = 4
}

/// <summary>系统这天要写进正班格的事实。</summary>
/// <param name="WorkHours">正班工时，小时，已取一位小数；周六整天记加班的人这天为 0。</param>
/// <param name="Leaves">当天生效的各类请假分钟。</param>
/// <param name="WorkedAsOvertime">这天到岗了，工时整天记在加班行（周六出勤记加班的人）。</param>
public sealed record DepartmentSheetDay(DepartmentSheetDayState State, bool Pending, decimal WorkHours, bool PublicHoliday,
    IReadOnlyList<(LeaveType Type, int Minutes)> Leaves, int AbsentMinutes, bool WorkedAsOvertime = false)
{
    public static readonly DepartmentSheetDay Blank = new(DepartmentSheetDayState.Employed, false, 0m, false, Array.Empty<(LeaveType, int)>(), 0);
}

/// <summary>部门考勤表的一格：是数字时 <see cref="Hours"/> 有值（写成数值单元格，合计公式才数得到），否则写 <see cref="Text"/>。</summary>
public readonly record struct DepartmentSheetCell(decimal? Hours, string Text)
{
    public static readonly DepartmentSheetCell Empty = new(null, "");
    /// <summary>没有这一格（字典里取不到）与空格同样算空。</summary>
    public bool IsEmpty => Hours == null && string.IsNullOrEmpty(Text);
}

/// <summary>日结果 → 部门考勤表正班格的写法。符号沿用文员模板的标记说明：事假 ⊙、调休 ◆、司龄假（年假）◎、法定节假日 ▲、旷工 ○。</summary>
public static class DepartmentSheetCells
{
    public const string NotHiredYet = "未入职";
    public const string Left = "离职";
    public const string Pending = "待处理";

    /// <param name="leaveName">没有符号的假别写什么名字。</param>
    public static DepartmentSheetCell Regular(DepartmentSheetDay day, Func<LeaveType, string> leaveName)
    {
        switch (day.State)
        {
            case DepartmentSheetDayState.NotHiredYet: return new DepartmentSheetCell(null, NotHiredYet);
            case DepartmentSheetDayState.Left: return new DepartmentSheetCell(null, Left);
            case DepartmentSheetDayState.Manual or DepartmentSheetDayState.NotEmployed: return DepartmentSheetCell.Empty;
        }
        if (day.Pending) return new DepartmentSheetCell(null, Pending);
        // 半天假、部分旷工只写剩下的工时：格子要是数字，合计公式才数得到
        if (day.WorkHours > 0) return new DepartmentSheetCell(day.WorkHours, day.WorkHours.ToString("0.#", CultureInfo.InvariantCulture));
        // 人来了、工时在加班行：这天请的假、缺的工时只是一部分，正班格不能写成整天请假或旷工
        if (day.WorkedAsOvertime) return DepartmentSheetCell.Empty;
        if (day.PublicHoliday) return new DepartmentSheetCell(null, "▲");
        var leave = day.Leaves.Where(l => l.Minutes > 0).OrderByDescending(l => l.Minutes).Select(l => (LeaveType?)l.Type).FirstOrDefault();
        if (leave is { } type)
            return new DepartmentSheetCell(null, type switch
            {
                LeaveType.Personal => "⊙",
                LeaveType.CompensatoryTime => "◆",
                LeaveType.Annual => "◎",
                _ => leaveName(type)
            });
        return day.AbsentMinutes > 0 ? new DepartmentSheetCell(null, "○") : DepartmentSheetCell.Empty;
    }

    /// <summary>加班格：小时数，为 0 留空。</summary>
    public static DepartmentSheetCell Overtime(DepartmentSheetDay day, decimal overtimeHours)
        => day.State == DepartmentSheetDayState.Employed && overtimeHours > 0
            ? new DepartmentSheetCell(overtimeHours, overtimeHours.ToString("0.#", CultureInfo.InvariantCulture))
            : DepartmentSheetCell.Empty;
}

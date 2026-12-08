using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;
using Volo.Abp;

namespace JcStack.Attendance.Settlement;

/// <summary>不上班也照算出勤的日子：法定假是否计入应出勤与总出勤、哪些假别的请假计入总出勤。
/// 都来自租户设置，没有配置就是都不算。<paramref name="WeekdayLeaveTypes"/> 是周一至五那套总出勤另用的假别，为空引用时与整月同一套。</summary>
public sealed record AttendanceCreditRule(bool PublicHolidays, IReadOnlySet<LeaveType> LeaveTypes, IReadOnlySet<LeaveType>? WeekdayLeaveTypes = null)
{
    public static AttendanceCreditRule None { get; } = new(false, new HashSet<LeaveType>());

    /// <summary>设置里的假别是逗号分隔的 <see cref="LeaveType"/> 名称；写了不认识的名称即报错，不悄悄忽略。</summary>
    public static IReadOnlySet<LeaveType> ParseLeaveTypes(string? value)
    {
        var result = new HashSet<LeaveType>();
        foreach (var name in (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Enum.TryParse<LeaveType>(name, ignoreCase: true, out var type) || !Enum.IsDefined(type))
                throw new BusinessException(AttendanceErrorCodes.AttendanceCreditLeaveTypeInvalid).WithData("Value", name);
            result.Add(type);
        }
        return result;
    }

    public static string SerializeLeaveTypes(IEnumerable<LeaveType> types)
        => string.Join(",", types.Distinct().OrderBy(t => t).Select(t => t.ToString()));
}

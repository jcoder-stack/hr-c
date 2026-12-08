using System;

namespace JcStack.Attendance.Schedule;

/// <summary>拟写入的覆盖对某人某天排班的影响：现有排班行（From）与写入后重排的结果（To）。
/// 没有排班行或当天不在职时对应一侧为 null；<see cref="Closed"/> 与 <see cref="Unresolved"/> 的日子重排会原样保留，To 即 From。
/// Unresolved 指这天解析不出排班（如改成上班却没给班次、那天模式又是休息），写入后也改不了。</summary>
public sealed record OverridePreviewDay(Guid EmployeeId, DateOnly Date, DayKind? FromKind, Guid? FromShiftId,
    DayKind? ToKind, Guid? ToShiftId, bool Changed, bool Closed, bool Unresolved);

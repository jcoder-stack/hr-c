using System;

namespace JcStack.Attendance.Calculation;

/// <summary>一个人一天系统按打卡算出的加班分钟。</summary>
public sealed record DayOvertime(Guid EmployeeId, DateOnly Date, int Minutes);

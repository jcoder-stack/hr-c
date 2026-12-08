using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Schedule;

/// <summary>一段还没生成的排班区间，以及落在这段区间里的员工。按缺口起点分组，
/// 一个人的配置问题不该把整个租户拖进他那段大区间重排一遍。</summary>
public sealed record ScheduleHorizonGap(DateOnly From, DateOnly To, IReadOnlyCollection<Guid> EmployeeIds);

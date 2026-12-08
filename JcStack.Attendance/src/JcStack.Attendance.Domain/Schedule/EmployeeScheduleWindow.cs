using System;

namespace JcStack.Attendance.Schedule;

/// <summary>一个员工在某区间内应该持有排班行的那段子区间。由分配的生效/失效日与离职日决定，
/// 不是每个人都从区间起点排到区间终点——拿全局区间跟每个人比，会把合法的空缺算成缺口。</summary>
public sealed record EmployeeScheduleWindow(Guid EmployeeId, DateOnly From, DateOnly To);

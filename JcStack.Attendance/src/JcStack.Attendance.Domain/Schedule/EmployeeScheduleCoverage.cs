using System;

namespace JcStack.Attendance.Schedule;

/// <summary>一个员工在某区间内的排班覆盖情况。行数与首末跨度对不上就说明中间有洞——
/// 只看末日会把空洞漏掉：末日到了地平线不代表中间没缺。</summary>
public sealed record EmployeeScheduleCoverage(Guid EmployeeId, DateOnly First, DateOnly Last, int DayCount);

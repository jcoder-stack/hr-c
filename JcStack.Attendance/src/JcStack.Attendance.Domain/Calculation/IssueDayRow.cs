namespace JcStack.Attendance.Calculation;

/// <summary>一个异常日连同它的复核标记与归属；复核判定在仓储里与按人聚合共用同一个表达式。</summary>
/// <param name="DepartmentName">排在最前的部门（Order == 0）在 Department 主数据上的名字，只作查询排序键；
/// 展示给用户的完整多部门文本在应用层用 <c>DepartmentPathText</c> 现算，不读这个字段。</param>
/// <param name="AttendanceGroupName">这一天生效的组，取自日结果行自带的 AttendanceGroupId。</param>
public sealed record IssueDayRow(AttendanceDay Day, bool Reviewed, ReviewKind ReviewKind, string? DepartmentName, string? AttendanceGroupName);

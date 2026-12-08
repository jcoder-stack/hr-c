using System;

namespace JcStack.Attendance.Schedule;

/// <summary>某员工某天的排班解析不出来，以及解析失败的错误码。
/// 「生成器现在会不会抛」就是「配置对不对」的准确定义，所以这件事不落库，每次现算。
/// <paramref name="Detail"/> 是异常携带的定位信息（如被删的班次 Id），同一错误码下可能有几十上百天同质，
/// 没有它只能回服务端日志才能查到具体是哪一处配置坏了。</summary>
public sealed record ScheduleConfigurationIssue(Guid EmployeeId, DateOnly Date, string ErrorCode, string? Detail = null);

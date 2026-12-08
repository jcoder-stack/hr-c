using System;

namespace JcStack.Attendance;

public static class AttendanceTestData
{
    public static readonly Guid TenantId = Guid.Parse("33333333-0000-0000-0000-000000000001");
    public static readonly Guid DepartmentRootId = Guid.Parse("11111111-0000-0000-0000-000000000001");
    public static readonly Guid DepartmentChildId = Guid.Parse("11111111-0000-0000-0000-000000000002");
    public static readonly Guid EmployeeAId = Guid.Parse("22222222-0000-0000-0000-000000000001");
    public static readonly Guid EmployeeBId = Guid.Parse("22222222-0000-0000-0000-000000000002");
    public const string EmployeeAWeComId = "zhangsan";
    public const string EmployeeAName = "张三";
    public const string EmployeeBName = "李四";

    /// <summary>测试中扮演操作人的身份用户 id，配合 <see cref="CurrentUserName"/> 的用户查找替身使用。</summary>
    public static readonly Guid CurrentUserId = Guid.Parse("44444444-0000-0000-0000-000000000001");
    public const string CurrentUserName = "人事小王";
}

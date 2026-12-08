using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class GrantFlexibleHoursToPeriodRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 弹性时长原先挂在周期权限下；拆成独立权限后，已有库里持有周期查看/导出的角色要同步补上，现有用户的可见范围不变
            migrationBuilder.Sql(@"
INSERT INTO ""AbpPermissionGrants"" (""Id"", ""TenantId"", ""Name"", ""ProviderName"", ""ProviderKey"")
SELECT gen_random_uuid(), g.""TenantId"", m.target, 'R', g.""ProviderKey""
FROM ""AbpPermissionGrants"" g
JOIN (VALUES ('Attendance.Periods', 'Attendance.FlexibleHours'),
             ('Attendance.Periods.Export', 'Attendance.FlexibleHours.Export')) AS m(source, target) ON g.""Name"" = m.source
WHERE g.""ProviderName"" = 'R'
  AND NOT EXISTS (SELECT 1 FROM ""AbpPermissionGrants"" x
                  WHERE x.""Name"" = m.target AND x.""ProviderName"" = 'R' AND x.""ProviderKey"" = g.""ProviderKey""
                    AND x.""TenantId"" IS NOT DISTINCT FROM g.""TenantId"");");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 不回删：补出的授权可能已被管理员调整，无法区分是迁移补的还是后来手授的
        }
    }
}

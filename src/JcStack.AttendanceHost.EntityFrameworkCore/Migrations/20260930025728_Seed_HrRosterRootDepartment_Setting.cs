using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Seed_HrRosterRootDepartment_Setting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 原先花名册导入按「唯一一个以“公司”结尾的一级部门」猜根；改成租户设置后，为已有库按同一规则落一次值，行为不变
            migrationBuilder.Sql(@"
INSERT INTO ""AbpSettings"" (""Id"", ""Name"", ""Value"", ""ProviderName"", ""ProviderKey"")
SELECT gen_random_uuid(), 'Attendance.Import.HrRosterRootDepartment', MIN(d.""Name""), 'T', CAST(d.""TenantId"" AS text)
FROM ""AttDepartments"" d
WHERE d.""ParentId"" IS NULL AND NOT d.""IsDeleted"" AND d.""Name"" LIKE '%公司'
GROUP BY d.""TenantId""
HAVING COUNT(*) = 1
   AND NOT EXISTS (
       SELECT 1 FROM ""AbpSettings"" s
       WHERE s.""Name"" = 'Attendance.Import.HrRosterRootDepartment' AND s.""ProviderName"" = 'T'
         AND s.""ProviderKey"" IS NOT DISTINCT FROM CAST(d.""TenantId"" AS text));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 不回删：设置值可能已被 HR 改过或确认过，无法区分是种子还是人工填写
        }
    }
}

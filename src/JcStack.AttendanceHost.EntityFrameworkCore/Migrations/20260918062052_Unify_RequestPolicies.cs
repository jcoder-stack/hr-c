using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Unify_RequestPolicies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttLeavePolicies_TenantId_LeaveType",
                table: "AttLeavePolicies");

            migrationBuilder.RenameTable(
                name: "AttLeavePolicies",
                newName: "AttRequestPolicies");

            migrationBuilder.Sql("""ALTER TABLE "AttRequestPolicies" RENAME CONSTRAINT "PK_AttLeavePolicies" TO "PK_AttRequestPolicies";""");

            migrationBuilder.AddColumn<int>(
                name: "Kind",
                table: "AttRequestPolicies",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AlterColumn<int>(
                name: "LeaveType",
                table: "AttRequestPolicies",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.CreateIndex(
                name: "IX_AttRequestPolicies_TenantId_Kind_LeaveType",
                table: "AttRequestPolicies",
                columns: new[] { "TenantId", "Kind", "LeaveType" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            // 外出与出差的口径原先是六项租户设置，只搬业务方真正配过的：一项都没配过的宿主或租户不插行，
            // 没有口径即按原样计入，不能让设置定义里的默认值（步长 30）变成没人授权过的取整规则。
            // 只配了其中几项时，没配的沿用设置定义的原默认值，与迁移前的核算结果一致。设置值按 ABP 的租户提供者
            // （ProviderName = 'T'，ProviderKey 为租户 Id，宿主为空）匹配。DeductLunch 取 false：与迁移前外出 / 出差按班段整段计入的结果一致；业务方需要扣午休时在申请口径页打开。
            migrationBuilder.Sql("""
                WITH tenants AS (
                    SELECT NULL::text AS provider_key
                    UNION
                    SELECT DISTINCT "ProviderKey"
                    FROM "AbpSettings"
                    WHERE "ProviderName" = 'T'
                      AND ("Name" LIKE 'Attendance.Calc.Outing.%' OR "Name" LIKE 'Attendance.Calc.BusinessTrip.%')
                ),
                kinds (kind, prefix) AS (
                    VALUES (1, 'Attendance.Calc.Outing.'::text), (2, 'Attendance.Calc.BusinessTrip.'::text)
                )
                INSERT INTO "AttRequestPolicies"
                    ("Id", "TenantId", "Kind", "LeaveType", "DurationBasis", "MinimumMinutes", "RoundingMinutes", "RoundingMode", "DeductLunch", "ExtraProperties", "ConcurrencyStamp", "CreationTime", "IsDeleted")
                SELECT
                    gen_random_uuid(),
                    t.provider_key::uuid,
                    k.kind,
                    NULL,
                    0,
                    coalesce(nullif(v.minimum_minutes, '')::int, 0),
                    coalesce(nullif(v.rounding_minutes, '')::int, 30),
                    CASE v.rounding_mode WHEN 'Nearest' THEN 1 WHEN 'Down' THEN 2 ELSE 0 END,
                    false,
                    '{}',
                    replace(gen_random_uuid()::text, '-', ''),
                    now() AT TIME ZONE 'utc',
                    false
                FROM tenants t
                CROSS JOIN kinds k
                LEFT JOIN LATERAL (
                    SELECT
                        max(s."Value") FILTER (WHERE s."Name" = k.prefix || 'MinimumMinutes') AS minimum_minutes,
                        max(s."Value") FILTER (WHERE s."Name" = k.prefix || 'RoundingMinutes') AS rounding_minutes,
                        max(s."Value") FILTER (WHERE s."Name" = k.prefix || 'RoundingMode') AS rounding_mode
                    FROM "AbpSettings" s
                    WHERE s."ProviderName" = 'T'
                      AND s."ProviderKey" IS NOT DISTINCT FROM t.provider_key
                ) v ON true
                WHERE v.minimum_minutes IS NOT NULL OR v.rounding_minutes IS NOT NULL OR v.rounding_mode IS NOT NULL;
                """);

            migrationBuilder.Sql("""
                DELETE FROM "AbpSettings"
                WHERE "Name" LIKE 'Attendance.Calc.Outing.%' OR "Name" LIKE 'Attendance.Calc.BusinessTrip.%';
                """);

            migrationBuilder.Sql("""
                UPDATE "AbpPermissionGrants"
                SET "Name" = replace("Name", 'Attendance.LeavePolicies', 'Attendance.RequestPolicies')
                WHERE "Name" LIKE 'Attendance.LeavePolicies%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "AbpPermissionGrants"
                SET "Name" = replace("Name", 'Attendance.RequestPolicies', 'Attendance.LeavePolicies')
                WHERE "Name" LIKE 'Attendance.RequestPolicies%';
                """);

            // 外出与出差的口径回退后没有承载它的表；设置行不恢复，由业务方在模块设置页重新配置
            migrationBuilder.Sql("""DELETE FROM "AttRequestPolicies" WHERE "Kind" <> 0;""");

            migrationBuilder.DropIndex(
                name: "IX_AttRequestPolicies_TenantId_Kind_LeaveType",
                table: "AttRequestPolicies");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "AttRequestPolicies");

            migrationBuilder.AlterColumn<int>(
                name: "LeaveType",
                table: "AttRequestPolicies",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.Sql("""ALTER TABLE "AttRequestPolicies" RENAME CONSTRAINT "PK_AttRequestPolicies" TO "PK_AttLeavePolicies";""");

            migrationBuilder.RenameTable(
                name: "AttRequestPolicies",
                newName: "AttLeavePolicies");

            migrationBuilder.CreateIndex(
                name: "IX_AttLeavePolicies_TenantId_LeaveType",
                table: "AttLeavePolicies",
                columns: new[] { "TenantId", "LeaveType" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }
    }
}

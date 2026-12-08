using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class BulkImportRecalculatePeriods : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RecalculatePeriods",
                table: "AttBulkImportTasks",
                type: "text",
                nullable: false,
                defaultValue: "[]");

            // 未结束的任务按原来的开关回填：开着自动核算的只算所属月份那一期
            migrationBuilder.Sql("""
                UPDATE "AttBulkImportTasks"
                SET "RecalculatePeriods" = '["' || to_char("Month", 'YYYY-MM') || '"]'
                WHERE "AutoRecalculate" AND "Month" IS NOT NULL AND "Status" IN (0, 1, 2, 3, 4);
                """);

            // 已结束的任务旧开关下涉及的期都算勾选，免得执行视图把做过重算的旧任务显示成「不核算」
            migrationBuilder.Sql("""
                UPDATE "AttBulkImportTasks" t
                SET "RecalculatePeriods" = COALESCE(
                    (SELECT '[' || string_agg('"' || p."PeriodCode" || '"', ',' ORDER BY p."PeriodCode") || ']'
                     FROM "AttBulkImportTaskPeriods" p
                     WHERE p."BulkImportTaskId" = t."Id"),
                    '[]')
                WHERE t."AutoRecalculate" AND t."Status" IN (5, 6, 7);
                """);

            migrationBuilder.DropColumn(
                name: "AutoRecalculate",
                table: "AttBulkImportTasks");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AutoRecalculate",
                table: "AttBulkImportTasks",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("""UPDATE "AttBulkImportTasks" SET "AutoRecalculate" = "RecalculatePeriods" <> '[]';""");

            migrationBuilder.DropColumn(
                name: "RecalculatePeriods",
                table: "AttBulkImportTasks");
        }
    }
}

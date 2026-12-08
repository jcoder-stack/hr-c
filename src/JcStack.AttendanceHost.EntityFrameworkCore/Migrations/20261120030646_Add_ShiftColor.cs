using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_ShiftColor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ColorIndex",
                table: "AttShifts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // 现在在用的班次优先拿到互不相同的颜色：按近一个月起的排班天数从多到少轮流分配 1..8，
            // 每个租户各自从 1 起；没在用的与已删除的排在后面，同数按创建先后。
            // 起点取近一个月而不是今天：按打卡匹配的班次只出现在已核算的日子里，不在未来的排班上。
            migrationBuilder.Sql(@"
UPDATE ""AttShifts"" s SET ""ColorIndex"" = ranked.color
FROM (
    SELECT sh.""Id"",
           ((ROW_NUMBER() OVER (
               PARTITION BY sh.""TenantId""
               ORDER BY sh.""IsDeleted"", COALESCE(used.days, 0) DESC, sh.""CreationTime"", sh.""Id"") - 1) % 8) + 1 AS color
    FROM ""AttShifts"" sh
    LEFT JOIN (
        SELECT ""ShiftId"", COUNT(*) AS days
        FROM ""AttEmployeeDaySchedules""
        WHERE ""ShiftId"" IS NOT NULL AND ""Date"" >= CURRENT_DATE - 31
        GROUP BY ""ShiftId""
    ) used ON used.""ShiftId"" = sh.""Id""
) ranked
WHERE s.""Id"" = ranked.""Id"";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ColorIndex",
                table: "AttShifts");
        }
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class OvertimeRoundingMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RoundingMode",
                table: "AttAttendanceGroupOvertimeRules",
                type: "integer",
                nullable: true);

            // 改动前取整单位只有向下一种含义，已有规则行沿用，不改变任何结果
            migrationBuilder.Sql("UPDATE \"AttAttendanceGroupOvertimeRules\" SET \"RoundingMode\" = 2;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RoundingMode",
                table: "AttAttendanceGroupOvertimeRules");
        }
    }
}

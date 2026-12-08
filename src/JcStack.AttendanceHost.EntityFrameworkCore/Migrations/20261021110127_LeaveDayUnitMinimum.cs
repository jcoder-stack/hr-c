using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class LeaveDayUnitMinimum : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MinimumHalfDays",
                table: "AttRequestPolicies",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // 已按天计量的口径在 rc.26 里就是「至少半天」，迁移后保持原行为；按天时分钟起步与取整不生效，一并清掉
            migrationBuilder.Sql("UPDATE \"AttRequestPolicies\" SET \"MinimumHalfDays\" = 1, \"MinimumMinutes\" = 0, \"RoundingMinutes\" = 0 WHERE \"Unit\" = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MinimumHalfDays",
                table: "AttRequestPolicies");
        }
    }
}

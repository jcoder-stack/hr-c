using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Rename_RulePriority_And_Widen_Summary_Department : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "TagPriority",
                table: "AttAssignmentRules",
                newName: "Priority");

            migrationBuilder.AlterColumn<string>(
                name: "DepartmentName",
                table: "AttEmployeePeriodSummaries",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(128)",
                oldMaxLength: 128,
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "Priority",
                table: "AttAssignmentRules",
                newName: "TagPriority");

            // 收窄前截断多部门拼接的长文本，否则超长行会让 ALTER 失败
            migrationBuilder.Sql(@"
UPDATE ""AttEmployeePeriodSummaries""
SET ""DepartmentName"" = LEFT(""DepartmentName"", 128)
WHERE length(""DepartmentName"") > 128;");

            migrationBuilder.AlterColumn<string>(
                name: "DepartmentName",
                table: "AttEmployeePeriodSummaries",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(1024)",
                oldMaxLength: 1024,
                oldNullable: true);
        }
    }
}

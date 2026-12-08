using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class AddEmployeeEmploymentsJson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Employments",
                table: "AttEmployees",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            // 每名员工按原来的入离职日期生成一段；两者都空也生成，保证「至少一段」。键名与日期格式同 EF 写出的 JSON
            migrationBuilder.Sql("""
                UPDATE "AttEmployees"
                SET "Employments" = jsonb_build_array(jsonb_build_object('HireDate', "HireDate", 'LeaveDate', "LeaveDate"));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Employments",
                table: "AttEmployees");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_EmployeeDaySchedules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttEmployeeDaySchedules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    AttendanceGroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    ShiftId = table.Column<Guid>(type: "uuid", nullable: true),
                    WindowStartUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    WindowEndUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    AssignmentSource = table.Column<int>(type: "integer", nullable: false),
                    DecidedBy = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttEmployeeDaySchedules", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeDaySchedules_TenantId_AttendanceGroupId_Date",
                table: "AttEmployeeDaySchedules",
                columns: new[] { "TenantId", "AttendanceGroupId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeDaySchedules_TenantId_EmployeeId_Date",
                table: "AttEmployeeDaySchedules",
                columns: new[] { "TenantId", "EmployeeId", "Date" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttEmployeeDaySchedules");
        }
    }
}

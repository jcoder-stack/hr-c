using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_Date_Indexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_AttPunchRecords_TenantId_PunchTimeUtc",
                table: "AttPunchRecords",
                columns: new[] { "TenantId", "PunchTimeUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeDaySchedules_TenantId_Date",
                table: "AttEmployeeDaySchedules",
                columns: new[] { "TenantId", "Date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttPunchRecords_TenantId_PunchTimeUtc",
                table: "AttPunchRecords");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeDaySchedules_TenantId_Date",
                table: "AttEmployeeDaySchedules");
        }
    }
}

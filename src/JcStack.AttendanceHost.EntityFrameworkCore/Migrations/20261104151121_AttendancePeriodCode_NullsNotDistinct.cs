using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class AttendancePeriodCode_NullsNotDistinct : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttAttendancePeriods_TenantId_Code",
                table: "AttAttendancePeriods");

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendancePeriods_TenantId_Code",
                table: "AttAttendancePeriods",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttAttendancePeriods_TenantId_Code",
                table: "AttAttendancePeriods");

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendancePeriods_TenantId_Code",
                table: "AttAttendancePeriods",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }
    }
}

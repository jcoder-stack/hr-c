using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_HolidayCalendarIsDefault : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsDefault",
                table: "AttHolidayCalendars",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("""UPDATE "AttHolidayCalendars" SET "IsDefault" = true WHERE "Code" = 'DEFAULT' AND "IsDeleted" = false AND "IsActive" = true;""");

            migrationBuilder.CreateIndex(
                name: "IX_AttHolidayCalendars_TenantId_Year",
                table: "AttHolidayCalendars",
                columns: new[] { "TenantId", "Year" },
                unique: true,
                filter: "\"IsDefault\" = true AND \"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttHolidayCalendars_TenantId_Year",
                table: "AttHolidayCalendars");

            migrationBuilder.DropColumn(
                name: "IsDefault",
                table: "AttHolidayCalendars");
        }
    }
}

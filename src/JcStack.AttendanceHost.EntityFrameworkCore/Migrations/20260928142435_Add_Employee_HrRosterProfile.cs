using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_Employee_HrRosterProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ArchiveNo",
                table: "AttEmployees",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Factory",
                table: "AttEmployees",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Gender",
                table: "AttEmployees",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Grade",
                table: "AttEmployees",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RosterGroupName",
                table: "AttEmployees",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployees_TenantId_ArchiveNo",
                table: "AttEmployees",
                columns: new[] { "TenantId", "ArchiveNo" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttEmployees_TenantId_ArchiveNo",
                table: "AttEmployees");

            migrationBuilder.DropColumn(
                name: "ArchiveNo",
                table: "AttEmployees");

            migrationBuilder.DropColumn(
                name: "Factory",
                table: "AttEmployees");

            migrationBuilder.DropColumn(
                name: "Gender",
                table: "AttEmployees");

            migrationBuilder.DropColumn(
                name: "Grade",
                table: "AttEmployees");

            migrationBuilder.DropColumn(
                name: "RosterGroupName",
                table: "AttEmployees");
        }
    }
}

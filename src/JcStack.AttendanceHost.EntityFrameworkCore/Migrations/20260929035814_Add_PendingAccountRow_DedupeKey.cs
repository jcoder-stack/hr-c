using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_PendingAccountRow_DedupeKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DedupeKey",
                table: "AttPendingAccountRows",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_AttPendingAccountRows_TenantId_Kind_Account_DedupeKey",
                table: "AttPendingAccountRows",
                columns: new[] { "TenantId", "Kind", "Account", "DedupeKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttPendingAccountRows_TenantId_Kind_Account_DedupeKey",
                table: "AttPendingAccountRows");

            migrationBuilder.DropColumn(
                name: "DedupeKey",
                table: "AttPendingAccountRows");
        }
    }
}

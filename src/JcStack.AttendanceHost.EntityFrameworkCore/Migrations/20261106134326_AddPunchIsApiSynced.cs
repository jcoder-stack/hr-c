using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class AddPunchIsApiSynced : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsApiSynced",
                table: "AttPunchRecords",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // 接口同步批次写入的企微卡才算接口来源；补卡、人工卡不算
            migrationBuilder.Sql("""
                UPDATE "AttPunchRecords" p SET "IsApiSynced" = true
                FROM "AttImportBatches" b
                WHERE p."ImportBatchId" = b."Id" AND b."Origin" = 1 AND p."Source" = 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsApiSynced",
                table: "AttPunchRecords");
        }
    }
}

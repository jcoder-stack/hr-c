using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_PunchRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttPunchRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    PunchTimeUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    ExternalRecordId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ImportBatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    Remark = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    ExtraProperties = table.Column<string>(type: "text", nullable: false),
                    ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModificationTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LastModifierId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    DeleterId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletionTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttPunchRecords", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttPunchRecords_ImportBatchId",
                table: "AttPunchRecords",
                column: "ImportBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_AttPunchRecords_TenantId_EmployeeId_PunchTimeUtc",
                table: "AttPunchRecords",
                columns: new[] { "TenantId", "EmployeeId", "PunchTimeUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AttPunchRecords_TenantId_Source_ExternalRecordId",
                table: "AttPunchRecords",
                columns: new[] { "TenantId", "Source", "ExternalRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttPunchRecords");
        }
    }
}

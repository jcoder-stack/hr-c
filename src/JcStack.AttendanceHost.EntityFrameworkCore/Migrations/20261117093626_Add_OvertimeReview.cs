using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_OvertimeReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Figures_SaturdayOvertimeMinutes",
                table: "AttEmployeePeriodSummaries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Figures_SundayOvertimeMinutes",
                table: "AttEmployeePeriodSummaries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Figures_WeekdayOvertimeMinutes",
                table: "AttEmployeePeriodSummaries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "AttOvertimeDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Basis = table.Column<int>(type: "integer", nullable: false),
                    ManualMinutes = table.Column<int>(type: "integer", nullable: true),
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
                    table.PrimaryKey("PK_AttOvertimeDecisions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttOvertimeRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    StartTime = table.Column<TimeSpan>(type: "interval", nullable: false),
                    EndTime = table.Column<TimeSpan>(type: "interval", nullable: false),
                    StatedMinutes = table.Column<int>(type: "integer", nullable: false),
                    Position = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Output = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    Remark = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    ImportBatchId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_AttOvertimeRequests", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttOvertimeDecisions_TenantId_Date",
                table: "AttOvertimeDecisions",
                columns: new[] { "TenantId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_AttOvertimeDecisions_TenantId_EmployeeId_Date",
                table: "AttOvertimeDecisions",
                columns: new[] { "TenantId", "EmployeeId", "Date" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttOvertimeRequests_ImportBatchId",
                table: "AttOvertimeRequests",
                column: "ImportBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_AttOvertimeRequests_TenantId_Date",
                table: "AttOvertimeRequests",
                columns: new[] { "TenantId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_AttOvertimeRequests_TenantId_EmployeeId_Date",
                table: "AttOvertimeRequests",
                columns: new[] { "TenantId", "EmployeeId", "Date" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttOvertimeDecisions");

            migrationBuilder.DropTable(
                name: "AttOvertimeRequests");

            migrationBuilder.DropColumn(
                name: "Figures_SaturdayOvertimeMinutes",
                table: "AttEmployeePeriodSummaries");

            migrationBuilder.DropColumn(
                name: "Figures_SundayOvertimeMinutes",
                table: "AttEmployeePeriodSummaries");

            migrationBuilder.DropColumn(
                name: "Figures_WeekdayOvertimeMinutes",
                table: "AttEmployeePeriodSummaries");
        }
    }
}

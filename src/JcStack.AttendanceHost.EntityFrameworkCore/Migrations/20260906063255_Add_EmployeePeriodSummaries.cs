using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_EmployeePeriodSummaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttEmployeePeriodSummaries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    PeriodId = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScheduledDays = table.Column<int>(type: "integer", nullable: false),
                    CalculatedDays = table.Column<int>(type: "integer", nullable: false),
                    IssueDays = table.Column<int>(type: "integer", nullable: false),
                    TotalWorkMinutes = table.Column<int>(type: "integer", nullable: false),
                    AbsentMinutes = table.Column<int>(type: "integer", nullable: false),
                    AbsentDays = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    LeaveMinutes = table.Column<int>(type: "integer", nullable: false),
                    LeaveDays = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    OutingMinutes = table.Column<int>(type: "integer", nullable: false),
                    OutingDays = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    BusinessTripMinutes = table.Column<int>(type: "integer", nullable: false),
                    BusinessTripDays = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    ActualWorkDays = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    LateCount = table.Column<int>(type: "integer", nullable: false),
                    LateMinutes = table.Column<int>(type: "integer", nullable: false),
                    EarlyLeaveCount = table.Column<int>(type: "integer", nullable: false),
                    EarlyLeaveMinutes = table.Column<int>(type: "integer", nullable: false),
                    MissingCheckInCount = table.Column<int>(type: "integer", nullable: false),
                    MissingCheckOutCount = table.Column<int>(type: "integer", nullable: false),
                    OvertimeMinutes = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("PK_AttEmployeePeriodSummaries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttSummaryLeaveByType",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    LeaveType = table.Column<int>(type: "integer", nullable: false),
                    Minutes = table.Column<int>(type: "integer", nullable: false),
                    Days = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    EmployeePeriodSummaryId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttSummaryLeaveByType", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttSummaryLeaveByType_AttEmployeePeriodSummaries_EmployeePe~",
                        column: x => x.EmployeePeriodSummaryId,
                        principalTable: "AttEmployeePeriodSummaries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeePeriodSummaries_TenantId_PeriodId_EmployeeId",
                table: "AttEmployeePeriodSummaries",
                columns: new[] { "TenantId", "PeriodId", "EmployeeId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttSummaryLeaveByType_EmployeePeriodSummaryId",
                table: "AttSummaryLeaveByType",
                column: "EmployeePeriodSummaryId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttSummaryLeaveByType");

            migrationBuilder.DropTable(
                name: "AttEmployeePeriodSummaries");
        }
    }
}

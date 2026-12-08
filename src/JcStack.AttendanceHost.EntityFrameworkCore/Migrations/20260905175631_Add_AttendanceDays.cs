using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_AttendanceDays : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttAttendanceDays",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    ScheduleVersion = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    AttendanceGroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    ShiftId = table.Column<Guid>(type: "uuid", nullable: true),
                    TotalWorkMinutes = table.Column<int>(type: "integer", nullable: false),
                    LeaveMinutes = table.Column<int>(type: "integer", nullable: false),
                    OutingMinutes = table.Column<int>(type: "integer", nullable: false),
                    BusinessTripMinutes = table.Column<int>(type: "integer", nullable: false),
                    LateMinutes = table.Column<int>(type: "integer", nullable: false),
                    EarlyLeaveMinutes = table.Column<int>(type: "integer", nullable: false),
                    AbsentMinutes = table.Column<int>(type: "integer", nullable: false),
                    PunchCount = table.Column<int>(type: "integer", nullable: false),
                    IssueFlags = table.Column<int>(type: "integer", nullable: false),
                    CalculatedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    RecalculationRunId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_AttAttendanceDays", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttAppliedRequests",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    LeaveType = table.Column<int>(type: "integer", nullable: true),
                    RawMinutes = table.Column<int>(type: "integer", nullable: false),
                    EffectiveMinutes = table.Column<int>(type: "integer", nullable: false),
                    AttendanceDayId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttAppliedRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttAppliedRequests_AttAttendanceDays_AttendanceDayId",
                        column: x => x.AttendanceDayId,
                        principalTable: "AttAttendanceDays",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AttCalculationWarnings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Message = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    AttendanceDayId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttCalculationWarnings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttCalculationWarnings_AttAttendanceDays_AttendanceDayId",
                        column: x => x.AttendanceDayId,
                        principalTable: "AttAttendanceDays",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AttSegmentResults",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Index = table.Column<int>(type: "integer", nullable: false),
                    PlannedStartUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    PlannedEndUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ExpectedStartUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ExpectedEndUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CheckInUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CheckOutUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    WorkMinutes = table.Column<int>(type: "integer", nullable: false),
                    ArrivalDelayMinutes = table.Column<int>(type: "integer", nullable: false),
                    DepartureAdvanceMinutes = table.Column<int>(type: "integer", nullable: false),
                    LateMinutes = table.Column<int>(type: "integer", nullable: false),
                    EarlyLeaveMinutes = table.Column<int>(type: "integer", nullable: false),
                    AbsentMinutes = table.Column<int>(type: "integer", nullable: false),
                    Flags = table.Column<int>(type: "integer", nullable: false),
                    AttendanceDayId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttSegmentResults", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttSegmentResults_AttAttendanceDays_AttendanceDayId",
                        column: x => x.AttendanceDayId,
                        principalTable: "AttAttendanceDays",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttAppliedRequests_AttendanceDayId",
                table: "AttAppliedRequests",
                column: "AttendanceDayId");

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendanceDays_TenantId_AttendanceGroupId_Date",
                table: "AttAttendanceDays",
                columns: new[] { "TenantId", "AttendanceGroupId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendanceDays_TenantId_Date_IssueFlags",
                table: "AttAttendanceDays",
                columns: new[] { "TenantId", "Date", "IssueFlags" });

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendanceDays_TenantId_EmployeeId_Date",
                table: "AttAttendanceDays",
                columns: new[] { "TenantId", "EmployeeId", "Date" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttCalculationWarnings_AttendanceDayId",
                table: "AttCalculationWarnings",
                column: "AttendanceDayId");

            migrationBuilder.CreateIndex(
                name: "IX_AttSegmentResults_AttendanceDayId_Index",
                table: "AttSegmentResults",
                columns: new[] { "AttendanceDayId", "Index" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttAppliedRequests");

            migrationBuilder.DropTable(
                name: "AttCalculationWarnings");

            migrationBuilder.DropTable(
                name: "AttSegmentResults");

            migrationBuilder.DropTable(
                name: "AttAttendanceDays");
        }
    }
}

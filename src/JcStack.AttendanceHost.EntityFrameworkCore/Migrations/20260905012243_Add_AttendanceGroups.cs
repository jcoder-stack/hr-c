using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_AttendanceGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttAttendanceGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    PatternType = table.Column<int>(type: "integer", nullable: false),
                    PatternWeek = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    PatternAltWeek = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    PatternSequence = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    PatternAnchorDate = table.Column<DateOnly>(type: "date", nullable: true),
                    HolidayCalendarCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    MonthlyOvertimeCapMinutes = table.Column<int>(type: "integer", nullable: true),
                    AfterCheckoutFloor = table.Column<TimeSpan>(type: "interval", nullable: true),
                    MakeupDeadlineHours = table.Column<int>(type: "integer", nullable: false),
                    GenerateIssues = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_AttAttendanceGroups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttAttendanceGroupOvertimeRules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Category = table.Column<int>(type: "integer", nullable: false),
                    Compensation = table.Column<int>(type: "integer", nullable: false),
                    Multiplier = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    RoundingMinutes = table.Column<int>(type: "integer", nullable: false),
                    DailyCapMinutes = table.Column<int>(type: "integer", nullable: true),
                    AttendanceGroupId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttAttendanceGroupOvertimeRules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttAttendanceGroupOvertimeRules_AttAttendanceGroups_Attenda~",
                        column: x => x.AttendanceGroupId,
                        principalTable: "AttAttendanceGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendanceGroupOvertimeRules_AttendanceGroupId_Category",
                table: "AttAttendanceGroupOvertimeRules",
                columns: new[] { "AttendanceGroupId", "Category" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendanceGroups_TenantId_Code",
                table: "AttAttendanceGroups",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttAttendanceGroupOvertimeRules");

            migrationBuilder.DropTable(
                name: "AttAttendanceGroups");
        }
    }
}

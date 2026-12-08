using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class AddWeComAttendanceSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "FromEmployeeSync",
                table: "AttRecalculationRuns",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "EmployeeId",
                table: "AttImportBatches",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Origin",
                table: "AttImportBatches",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "SyncRunId",
                table: "AttImportBatches",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AttSyncRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    Trigger = table.Column<int>(type: "integer", nullable: false),
                    Mode = table.Column<int>(type: "integer", nullable: false),
                    StartedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    StartedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    FinishedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    FailureReason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    DepartmentsCreated = table.Column<int>(type: "integer", nullable: false),
                    DepartmentsUpdated = table.Column<int>(type: "integer", nullable: false),
                    DepartmentsNotInOa = table.Column<int>(type: "integer", nullable: false),
                    EmployeesCreated = table.Column<int>(type: "integer", nullable: false),
                    EmployeesUpdated = table.Column<int>(type: "integer", nullable: false),
                    EmployeesLinked = table.Column<int>(type: "integer", nullable: false),
                    EmployeesLeft = table.Column<int>(type: "integer", nullable: false),
                    EmployeesUnmatched = table.Column<int>(type: "integer", nullable: false),
                    OaPeopleUnmatched = table.Column<int>(type: "integer", nullable: false),
                    AccountsBound = table.Column<int>(type: "integer", nullable: false),
                    AccountsRebound = table.Column<int>(type: "integer", nullable: false),
                    AccountConflicts = table.Column<int>(type: "integer", nullable: false),
                    UserAccountsCreated = table.Column<int>(type: "integer", nullable: false),
                    UserAccountsDeactivated = table.Column<int>(type: "integer", nullable: false),
                    UserAccountsReactivated = table.Column<int>(type: "integer", nullable: false),
                    Members = table.Column<int>(type: "integer", nullable: false),
                    MembersMissing = table.Column<int>(type: "integer", nullable: false),
                    PunchesCreated = table.Column<int>(type: "integer", nullable: false),
                    PunchesStaged = table.Column<int>(type: "integer", nullable: false),
                    RuleDays = table.Column<int>(type: "integer", nullable: false),
                    ApprovalsCreated = table.Column<int>(type: "integer", nullable: false),
                    ApprovalsUpdated = table.Column<int>(type: "integer", nullable: false),
                    ApprovalsRevoked = table.Column<int>(type: "integer", nullable: false),
                    ApprovalsStaged = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("PK_AttSyncRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttWeComMemberPresences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    Account = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    FirstSeenAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    LastSeenAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    MissingSinceUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ExtraProperties = table.Column<string>(type: "text", nullable: false),
                    ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttWeComMemberPresences", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttSyncRunItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    SyncRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<int>(type: "integer", nullable: false),
                    OaPersonId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    JobNum = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    WeComAccount = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ExternalKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Message = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttSyncRunItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttSyncRunItems_AttSyncRuns_SyncRunId",
                        column: x => x.SyncRunId,
                        principalTable: "AttSyncRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttSyncRunItems_SyncRunId",
                table: "AttSyncRunItems",
                column: "SyncRunId");

            migrationBuilder.CreateIndex(
                name: "IX_AttSyncRuns_TenantId_Source_StartedAtUtc",
                table: "AttSyncRuns",
                columns: new[] { "TenantId", "Source", "StartedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AttWeComMemberPresences_TenantId_Account",
                table: "AttWeComMemberPresences",
                columns: new[] { "TenantId", "Account" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttSyncRunItems");

            migrationBuilder.DropTable(
                name: "AttWeComMemberPresences");

            migrationBuilder.DropTable(
                name: "AttSyncRuns");

            migrationBuilder.DropColumn(
                name: "FromEmployeeSync",
                table: "AttRecalculationRuns");

            migrationBuilder.DropColumn(
                name: "EmployeeId",
                table: "AttImportBatches");

            migrationBuilder.DropColumn(
                name: "Origin",
                table: "AttImportBatches");

            migrationBuilder.DropColumn(
                name: "SyncRunId",
                table: "AttImportBatches");
        }
    }
}

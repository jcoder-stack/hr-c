using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class AddOvertimeMachine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttOvertimeMachinePeople",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    MachineNo = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    MachineName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_AttOvertimeMachinePeople", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttOvertimeMachinePunches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    PersonId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    MinuteOfDay = table.Column<int>(type: "integer", nullable: false),
                    ImportBatchId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttOvertimeMachinePunches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttOvertimeMachineRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    AttendanceGroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    StartTime = table.Column<TimeSpan>(type: "interval", nullable: true),
                    NightCutoff = table.Column<TimeSpan>(type: "interval", nullable: true),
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
                    table.PrimaryKey("PK_AttOvertimeMachineRules", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttOvertimeMachinePeople_EmployeeId",
                table: "AttOvertimeMachinePeople",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_AttOvertimeMachinePeople_TenantId_MachineNo_MachineName",
                table: "AttOvertimeMachinePeople",
                columns: new[] { "TenantId", "MachineNo", "MachineName" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttOvertimeMachinePunches_ImportBatchId",
                table: "AttOvertimeMachinePunches",
                column: "ImportBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_AttOvertimeMachinePunches_PersonId_Date",
                table: "AttOvertimeMachinePunches",
                columns: new[] { "PersonId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_AttOvertimeMachinePunches_TenantId_PersonId_Date_MinuteOfDay",
                table: "AttOvertimeMachinePunches",
                columns: new[] { "TenantId", "PersonId", "Date", "MinuteOfDay" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttOvertimeMachineRules_TenantId_AttendanceGroupId_Effectiv~",
                table: "AttOvertimeMachineRules",
                columns: new[] { "TenantId", "AttendanceGroupId", "EffectiveFrom" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttOvertimeMachinePeople");

            migrationBuilder.DropTable(
                name: "AttOvertimeMachinePunches");

            migrationBuilder.DropTable(
                name: "AttOvertimeMachineRules");
        }
    }
}

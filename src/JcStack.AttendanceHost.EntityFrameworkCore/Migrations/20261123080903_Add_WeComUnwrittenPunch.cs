using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_WeComUnwrittenPunch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttWeComUnwrittenPunches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    PunchTimeUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    SyncRunId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttWeComUnwrittenPunches", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttWeComUnwrittenPunches_TenantId_EmployeeId_Date_PunchTime~",
                table: "AttWeComUnwrittenPunches",
                columns: new[] { "TenantId", "EmployeeId", "Date", "PunchTimeUtc" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttWeComUnwrittenPunches");
        }
    }
}

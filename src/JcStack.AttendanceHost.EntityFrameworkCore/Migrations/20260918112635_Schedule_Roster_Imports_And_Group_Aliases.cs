using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Schedule_Roster_Imports_And_Group_Aliases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ImportBatchId",
                table: "AttScheduleOverrides",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ImportBatchId",
                table: "AttEmployeeAssignments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalRuleNames",
                table: "AttAttendanceGroups",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_AttScheduleOverrides_ImportBatchId",
                table: "AttScheduleOverrides",
                column: "ImportBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeAssignments_ImportBatchId",
                table: "AttEmployeeAssignments",
                column: "ImportBatchId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttScheduleOverrides_ImportBatchId",
                table: "AttScheduleOverrides");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeAssignments_ImportBatchId",
                table: "AttEmployeeAssignments");

            migrationBuilder.DropColumn(
                name: "ImportBatchId",
                table: "AttScheduleOverrides");

            migrationBuilder.DropColumn(
                name: "ImportBatchId",
                table: "AttEmployeeAssignments");

            migrationBuilder.DropColumn(
                name: "ExternalRuleNames",
                table: "AttAttendanceGroups");
        }
    }
}

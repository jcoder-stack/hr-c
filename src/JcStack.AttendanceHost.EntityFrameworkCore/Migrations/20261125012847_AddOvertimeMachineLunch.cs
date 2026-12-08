using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class AddOvertimeMachineLunch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeSpan>(
                name: "LunchEnd",
                table: "AttOvertimeMachineRules",
                type: "interval",
                nullable: true);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "LunchStart",
                table: "AttOvertimeMachineRules",
                type: "interval",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LunchEnd",
                table: "AttOvertimeMachineRules");

            migrationBuilder.DropColumn(
                name: "LunchStart",
                table: "AttOvertimeMachineRules");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_EmployeeExternalId_Binding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BindingSource",
                table: "AttEmployeeExternalIds",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "BoundAt",
                table: "AttEmployeeExternalIds",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BoundBy",
                table: "AttEmployeeExternalIds",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MatchedName",
                table: "AttEmployeeExternalIds",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BindingSource",
                table: "AttEmployeeExternalIds");

            migrationBuilder.DropColumn(
                name: "BoundAt",
                table: "AttEmployeeExternalIds");

            migrationBuilder.DropColumn(
                name: "BoundBy",
                table: "AttEmployeeExternalIds");

            migrationBuilder.DropColumn(
                name: "MatchedName",
                table: "AttEmployeeExternalIds");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_StatutoryHolidayYears : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttStatutoryHolidayYears",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Region = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SourceName = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    FetchedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    LastAttemptAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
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
                    table.PrimaryKey("PK_AttStatutoryHolidayYears", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttStatutoryHolidayEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Type = table.Column<int>(type: "integer", nullable: false),
                    Description = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    StatutoryHolidayYearId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttStatutoryHolidayEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttStatutoryHolidayEntries_AttStatutoryHolidayYears_Statuto~",
                        column: x => x.StatutoryHolidayYearId,
                        principalTable: "AttStatutoryHolidayYears",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttStatutoryHolidayEntries_StatutoryHolidayYearId_Date",
                table: "AttStatutoryHolidayEntries",
                columns: new[] { "StatutoryHolidayYearId", "Date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttStatutoryHolidayYears_Region_Year",
                table: "AttStatutoryHolidayYears",
                columns: new[] { "Region", "Year" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttStatutoryHolidayEntries");

            migrationBuilder.DropTable(
                name: "AttStatutoryHolidayYears");
        }
    }
}

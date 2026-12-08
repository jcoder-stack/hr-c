using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Move_AfterCheckoutFloor_To_Shift : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeSpan>(
                name: "AfterCheckoutFloor",
                table: "AttShifts",
                type: "interval",
                nullable: true);

            migrationBuilder.Sql("""
                DO $$
                BEGIN
                  IF EXISTS (
                    SELECT 1 FROM "AttAttendanceGroups" g
                    WHERE g."IsDeleted" = false AND g."AfterCheckoutFloor" IS NOT NULL AND g."PatternShiftId" IS NOT NULL
                    GROUP BY g."PatternShiftId" HAVING count(DISTINCT g."AfterCheckoutFloor") > 1
                  ) THEN
                    RAISE EXCEPTION 'AttAttendanceGroups: groups sharing a shift disagree on AfterCheckoutFloor';
                  END IF;

                  IF EXISTS (
                    SELECT 1 FROM "AttAttendanceGroups"
                    WHERE "IsDeleted" = false AND "AfterCheckoutFloor" IS NOT NULL AND "PatternShiftId" IS NULL
                  ) THEN
                    RAISE EXCEPTION 'AttAttendanceGroups: a group without a pattern shift carries an AfterCheckoutFloor that cannot be moved';
                  END IF;
                END $$;
                """);

            migrationBuilder.Sql("""
                UPDATE "AttShifts" s SET "AfterCheckoutFloor" = src.f
                FROM (
                  SELECT "PatternShiftId" AS sid, min("AfterCheckoutFloor") AS f
                  FROM "AttAttendanceGroups"
                  WHERE "IsDeleted" = false AND "AfterCheckoutFloor" IS NOT NULL AND "PatternShiftId" IS NOT NULL
                  GROUP BY "PatternShiftId"
                ) src WHERE s."Id" = src.sid;
                """);

            migrationBuilder.DropColumn(
                name: "AfterCheckoutFloor",
                table: "AttAttendanceGroups");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeSpan>(
                name: "AfterCheckoutFloor",
                table: "AttAttendanceGroups",
                type: "interval",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE "AttAttendanceGroups" g SET "AfterCheckoutFloor" = s."AfterCheckoutFloor"
                FROM "AttShifts" s
                WHERE g."PatternShiftId" = s."Id" AND g."IsDeleted" = false;
                """);

            migrationBuilder.DropColumn(
                name: "AfterCheckoutFloor",
                table: "AttShifts");
        }
    }
}

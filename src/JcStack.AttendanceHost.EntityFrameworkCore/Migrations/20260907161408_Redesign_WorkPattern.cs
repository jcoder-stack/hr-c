using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Redesign_WorkPattern : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(name: "PatternShiftId", table: "AttAttendanceGroups", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<string>(name: "PatternRestDays", table: "AttAttendanceGroups", type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<string>(name: "PatternAltRestDays", table: "AttAttendanceGroups", type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "");

            // 七格里至多一种班次才能机械转换；不满足就中止迁移，由人处理
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                  IF EXISTS (
                    SELECT 1 FROM "AttAttendanceGroups" g
                    CROSS JOIN LATERAL (
                      SELECT count(DISTINCT x) AS c
                      FROM unnest(string_to_array(coalesce(g."PatternWeek", '') || ',' || coalesce(g."PatternAltWeek", ''), ',')) AS x
                      WHERE x <> ''
                    ) s
                    WHERE g."PatternType" IN (0, 1) AND g."IsDeleted" = false AND s.c <> 1
                  ) THEN
                    RAISE EXCEPTION 'AttAttendanceGroups: weekly patterns must reference exactly one shift before conversion';
                  END IF;
                END $$;
                """);

            // 已软删除的组不参与转换，若日后被恢复将读到「无班次」，需人工补录
            migrationBuilder.Sql("""
                UPDATE "AttAttendanceGroups" g SET
                  "PatternShiftId" = (SELECT x::uuid FROM unnest(string_to_array(g."PatternWeek", ',')) AS x WHERE x <> '' LIMIT 1),
                  "PatternRestDays" = CASE WHEN coalesce(g."PatternWeek", '') = '' THEN ''
                                            ELSE coalesce((SELECT string_agg((t.i - 1)::text, ',' ORDER BY t.i)
                                                           FROM unnest(string_to_array(g."PatternWeek", ',')) WITH ORDINALITY AS t(x, i) WHERE t.x = ''), '') END,
                  "PatternAltRestDays" = CASE WHEN g."PatternType" = 1 AND coalesce(g."PatternAltWeek", '') <> ''
                                              THEN coalesce((SELECT string_agg((t.i - 1)::text, ',' ORDER BY t.i)
                                                             FROM unnest(string_to_array(g."PatternAltWeek", ',')) WITH ORDINALITY AS t(x, i) WHERE t.x = ''), '')
                                              ELSE '' END
                WHERE g."PatternType" IN (0, 1) AND g."IsDeleted" = false;
                """);

            migrationBuilder.DropColumn(name: "PatternWeek", table: "AttAttendanceGroups");
            migrationBuilder.DropColumn(name: "PatternAltWeek", table: "AttAttendanceGroups");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "PatternWeek", table: "AttAttendanceGroups", type: "character varying(512)", maxLength: 512, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<string>(name: "PatternAltWeek", table: "AttAttendanceGroups", type: "character varying(512)", maxLength: 512, nullable: false, defaultValue: "");
            migrationBuilder.Sql("""
                UPDATE "AttAttendanceGroups" g SET
                  "PatternWeek" = CASE WHEN g."PatternType" IN (0, 1)
                                       THEN coalesce((SELECT string_agg(CASE WHEN i::text = ANY(string_to_array(g."PatternRestDays", ',')) THEN '' ELSE replace(g."PatternShiftId"::text, '-', '') END, ',' ORDER BY i) FROM generate_series(0, 6) AS i), '')
                                       ELSE '' END,
                  "PatternAltWeek" = CASE WHEN g."PatternType" = 1
                                          THEN coalesce((SELECT string_agg(CASE WHEN i::text = ANY(string_to_array(g."PatternAltRestDays", ',')) THEN '' ELSE replace(g."PatternShiftId"::text, '-', '') END, ',' ORDER BY i) FROM generate_series(0, 6) AS i), '')
                                          ELSE '' END;
                """);
            migrationBuilder.DropColumn(name: "PatternShiftId", table: "AttAttendanceGroups");
            migrationBuilder.DropColumn(name: "PatternRestDays", table: "AttAttendanceGroups");
            migrationBuilder.DropColumn(name: "PatternAltRestDays", table: "AttAttendanceGroups");
        }
    }
}

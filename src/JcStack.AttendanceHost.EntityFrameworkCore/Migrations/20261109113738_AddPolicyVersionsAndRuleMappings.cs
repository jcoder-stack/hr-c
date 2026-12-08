using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class AddPolicyVersionsAndRuleMappings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "RulesEffectiveFrom",
                table: "AttShifts",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WeComRuleId",
                table: "AttEmployeeRuleSpans",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WeComRuleId",
                table: "AttEmployeeRuleObservations",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "RulesEffectiveFrom",
                table: "AttAttendanceGroups",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AttAttendanceGroupVersions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    Rules = table.Column<string>(type: "text", nullable: false),
                    AttendanceGroupId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttAttendanceGroupVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttAttendanceGroupVersions_AttAttendanceGroups_AttendanceGr~",
                        column: x => x.AttendanceGroupId,
                        principalTable: "AttAttendanceGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AttRuleGroupMappings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    AttendanceGroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    EffectiveTo = table.Column<DateOnly>(type: "date", nullable: true),
                    WeComRuleId = table.Column<long>(type: "bigint", nullable: true),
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
                    table.PrimaryKey("PK_AttRuleGroupMappings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttShiftVersions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    Rules = table.Column<string>(type: "text", nullable: false),
                    ShiftId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttShiftVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttShiftVersions_AttShifts_ShiftId",
                        column: x => x.ShiftId,
                        principalTable: "AttShifts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendanceGroupVersions_AttendanceGroupId_EffectiveFrom",
                table: "AttAttendanceGroupVersions",
                columns: new[] { "AttendanceGroupId", "EffectiveFrom" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttRuleGroupMappings_TenantId_Name",
                table: "AttRuleGroupMappings",
                columns: new[] { "TenantId", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_AttShiftVersions_ShiftId_EffectiveFrom",
                table: "AttShiftVersions",
                columns: new[] { "ShiftId", "EffectiveFrom" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            // 现有组和班次上的规则视为从 2026-10-01 起生效，更早的日子也沿用它（没有更早的版本）
            migrationBuilder.Sql(
                """
                UPDATE "AttAttendanceGroups" SET "RulesEffectiveFrom" = DATE '2026-10-01';
                UPDATE "AttShifts" SET "RulesEffectiveFrom" = DATE '2026-10-01';
                """);

            if (migrationBuilder.IsNpgsql())
            {
                // 对应表的初始行：启用中的组的名称、编码、旧别名各是一个候选名。
                // 去括号键只归一个组时登记去括号键；几个组共用同一个键（如「研发中心（二）」与「研发中心（三）」）时，
                // 带括号的候选名各自登记完整名称，去括号键只给不带括号的候选名，没有就不登记，留给 HR 在对应表里补。
                // 同租户内同一登记名（不分大小写）按编码先到先得。
                // 键的算法与 RuleNameKey.Normalize 一致：括号按深度计（含嵌套、未闭合括到末尾），空白取 .NET char.IsWhiteSpace 的字符集。
                // 只在迁移里写一次、不查封账：10 月已封账的库同样要有对应。
                migrationBuilder.Sql(
                    """
                    CREATE FUNCTION pg_temp.att_rule_name_key(name text) RETURNS text LANGUAGE plpgsql IMMUTABLE AS $$
                    DECLARE
                        key text := '';
                        depth int := 0;
                        c text;
                    BEGIN
                        FOREACH c IN ARRAY regexp_split_to_array(name, '') LOOP
                            IF c IN ('(', '（') THEN
                                depth := depth + 1;
                            ELSIF c IN (')', '）') THEN
                                IF depth > 0 THEN depth := depth - 1; END IF;
                            ELSIF depth = 0 AND c !~ '[\t\n\v\f\r \u0085\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000]' THEN
                                key := key || c;
                            END IF;
                        END LOOP;
                        RETURN key;
                    END $$;

                    WITH candidate AS (
                        SELECT g."TenantId", g."Id" AS group_id, g."Code" AS code, n.ord,
                               btrim(n.name) AS name, pg_temp.att_rule_name_key(n.name) AS key, n.name ~ '[()（）]' AS exact
                        FROM "AttAttendanceGroups" g
                        CROSS JOIN LATERAL (
                            SELECT 0::bigint AS ord, g."Name" AS name
                            UNION ALL
                            SELECT 1, g."Code"
                            UNION ALL
                            SELECT 1 + a.ord, a.alias
                            FROM json_array_elements_text(COALESCE(NULLIF(g."ExternalRuleNames", ''), '[]')::json) WITH ORDINALITY AS a(alias, ord)
                        ) n
                        WHERE g."IsDeleted" = false AND g."IsActive" = true AND n.name IS NOT NULL
                    ),
                    shared_key AS (
                        SELECT "TenantId", lower(key) AS lkey
                        FROM candidate WHERE key <> ''
                        GROUP BY "TenantId", lower(key)
                        HAVING count(DISTINCT group_id) > 1
                    ),
                    entry AS (
                        SELECT c."TenantId", c.group_id, c.code, c.ord,
                               CASE WHEN s.lkey IS NOT NULL AND c.exact THEN c.name ELSE c.key END AS name
                        FROM candidate c
                        LEFT JOIN shared_key s ON s."TenantId" IS NOT DISTINCT FROM c."TenantId" AND s.lkey = lower(c.key)
                        WHERE c.key <> ''
                    ),
                    ranked AS (
                        SELECT e.*, row_number() OVER (PARTITION BY e."TenantId", lower(e.name) ORDER BY e.code COLLATE "C", e.group_id, e.ord) AS rn
                        FROM entry e
                        WHERE length(e.name) <= 128
                    )
                    INSERT INTO "AttRuleGroupMappings"
                        ("Id", "TenantId", "Name", "AttendanceGroupId", "EffectiveFrom", "EffectiveTo", "WeComRuleId", "ExtraProperties", "ConcurrencyStamp", "CreationTime", "IsDeleted")
                    SELECT
                        gen_random_uuid(),
                        r."TenantId",
                        r.name,
                        r.group_id,
                        DATE '2026-10-01',
                        NULL,
                        NULL,
                        '{}',
                        replace(gen_random_uuid()::text, '-', ''),
                        now() AT TIME ZONE 'utc',
                        false
                    FROM ranked r
                    WHERE r.rn = 1
                      AND NOT EXISTS (
                          SELECT 1 FROM "AttRuleGroupMappings" m
                          WHERE m."TenantId" IS NOT DISTINCT FROM r."TenantId" AND lower(m."Name") = lower(r.name) AND m."IsDeleted" = false);

                    DROP FUNCTION pg_temp.att_rule_name_key(text);
                    """);

                // 只兜底并发写入同一个名字（不分大小写）时在同一天出现两条有效对应；名字不同但去括号键相同的冲突只由领域服务按键查重，这里拦不住
                migrationBuilder.Sql(
                    """
                    CREATE EXTENSION IF NOT EXISTS btree_gist;
                    ALTER TABLE "AttRuleGroupMappings" ADD CONSTRAINT "EX_AttRuleGroupMappings_NoOverlap"
                    EXCLUDE USING gist (
                        COALESCE("TenantId", '00000000-0000-0000-0000-000000000000'::uuid) WITH =,
                        lower("Name") WITH =,
                        daterange("EffectiveFrom", COALESCE("EffectiveTo", 'infinity'::date), '[]') WITH &&
                    )
                    WHERE ("IsDeleted" = false);
                    """);
            }

            migrationBuilder.DropColumn(
                name: "ExternalRuleNames",
                table: "AttAttendanceGroups");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttAttendanceGroupVersions");

            migrationBuilder.DropTable(
                name: "AttRuleGroupMappings");

            migrationBuilder.DropTable(
                name: "AttShiftVersions");

            migrationBuilder.DropColumn(
                name: "RulesEffectiveFrom",
                table: "AttShifts");

            migrationBuilder.DropColumn(
                name: "WeComRuleId",
                table: "AttEmployeeRuleSpans");

            migrationBuilder.DropColumn(
                name: "WeComRuleId",
                table: "AttEmployeeRuleObservations");

            migrationBuilder.DropColumn(
                name: "RulesEffectiveFrom",
                table: "AttAttendanceGroups");

            // 别名已并入对应表，回退只恢复列，不回填
            migrationBuilder.AddColumn<string>(
                name: "ExternalRuleNames",
                table: "AttAttendanceGroups",
                type: "text",
                nullable: false,
                defaultValue: "[]");
        }
    }
}

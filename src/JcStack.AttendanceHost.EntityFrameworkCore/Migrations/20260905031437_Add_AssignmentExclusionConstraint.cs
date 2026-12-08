using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_AssignmentExclusionConstraint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.IsNpgsql())
            {
                migrationBuilder.Sql(
                    """
                    CREATE EXTENSION IF NOT EXISTS btree_gist;
                    ALTER TABLE "AttEmployeeAssignments" ADD CONSTRAINT "EX_AttEmployeeAssignments_NoOverlap"
                    EXCLUDE USING gist (
                        COALESCE("TenantId", '00000000-0000-0000-0000-000000000000'::uuid) WITH =,
                        "EmployeeId" WITH =,
                        "Source" WITH =,
                        daterange("EffectiveDate", COALESCE("ExpiryDate", 'infinity'::date), '[]') WITH &&
                    )
                    WHERE ("IsDeleted" = false);
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.IsNpgsql())
            {
                migrationBuilder.Sql(
                    """
                    ALTER TABLE "AttEmployeeAssignments" DROP CONSTRAINT IF EXISTS "EX_AttEmployeeAssignments_NoOverlap";
                    """);
            }
        }
    }
}

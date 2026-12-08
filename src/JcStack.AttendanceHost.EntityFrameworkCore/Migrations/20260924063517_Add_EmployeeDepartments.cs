using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_EmployeeDepartments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttEmployeeDepartments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    DepartmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Order = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttEmployeeDepartments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttEmployeeDepartments_AttEmployees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "AttEmployees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeDepartments_EmployeeId_DepartmentId",
                table: "AttEmployeeDepartments",
                columns: new[] { "EmployeeId", "DepartmentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeDepartments_TenantId_DepartmentId",
                table: "AttEmployeeDepartments",
                columns: new[] { "TenantId", "DepartmentId" });

            // 并存期回填：把既有单部门关系镜像进新表，顺序为 0（唯一部门）
            migrationBuilder.Sql(@"
INSERT INTO ""AttEmployeeDepartments"" (""Id"", ""TenantId"", ""EmployeeId"", ""DepartmentId"", ""Order"")
SELECT gen_random_uuid(), e.""TenantId"", e.""Id"", e.""DepartmentId"", 0
FROM ""AttEmployees"" e
WHERE e.""DepartmentId"" IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttEmployeeDepartments");
        }
    }
}

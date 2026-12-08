using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Drop_EmployeeDepartmentColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttEmployees_TenantId_DepartmentId",
                table: "AttEmployees");

            migrationBuilder.DropColumn(
                name: "DepartmentId",
                table: "AttEmployees");

            migrationBuilder.DropColumn(
                name: "DepartmentName",
                table: "AttEmployees");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "DepartmentId",
                table: "AttEmployees",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DepartmentName",
                table: "AttEmployees",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            // 回滚时用第一个部门（Order = 0）回填单部门列，否则回退后员工全部失去部门
            migrationBuilder.Sql(@"
UPDATE ""AttEmployees"" e
SET ""DepartmentId"" = ed.""DepartmentId"", ""DepartmentName"" = d.""Name""
FROM ""AttEmployeeDepartments"" ed
LEFT JOIN ""AttDepartments"" d ON d.""Id"" = ed.""DepartmentId""
WHERE ed.""EmployeeId"" = e.""Id"" AND ed.""Order"" = 0;");

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployees_TenantId_DepartmentId",
                table: "AttEmployees",
                columns: new[] { "TenantId", "DepartmentId" });
        }
    }
}

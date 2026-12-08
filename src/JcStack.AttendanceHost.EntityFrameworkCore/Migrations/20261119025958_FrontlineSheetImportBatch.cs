using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class FrontlineSheetImportBatch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttReconcileSnapshots_TenantId_PeriodCode_Kind",
                table: "AttReconcileSnapshots");

            migrationBuilder.AddColumn<Guid>(
                name: "ImportBatchId",
                table: "AttReconcileSnapshots",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttReconcileSnapshots_TenantId_PeriodCode_Kind_ImportBatchId",
                table: "AttReconcileSnapshots",
                columns: new[] { "TenantId", "PeriodCode", "Kind", "ImportBatchId" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttReconcileSnapshots_TenantId_PeriodCode_Kind_ImportBatchId",
                table: "AttReconcileSnapshots");

            migrationBuilder.DropColumn(
                name: "ImportBatchId",
                table: "AttReconcileSnapshots");

            migrationBuilder.CreateIndex(
                name: "IX_AttReconcileSnapshots_TenantId_PeriodCode_Kind",
                table: "AttReconcileSnapshots",
                columns: new[] { "TenantId", "PeriodCode", "Kind" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);
        }
    }
}

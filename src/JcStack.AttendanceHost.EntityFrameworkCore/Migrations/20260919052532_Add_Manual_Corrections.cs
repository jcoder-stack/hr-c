using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_Manual_Corrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CorrectionId",
                table: "AttPunchRecords",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalComment",
                table: "AttOutingRequests",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CorrectionId",
                table: "AttOutingRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalComment",
                table: "AttMakeupRequests",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CorrectionId",
                table: "AttMakeupRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalComment",
                table: "AttLeaveRequests",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CorrectionId",
                table: "AttLeaveRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalComment",
                table: "AttBusinessTripRequests",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CorrectionId",
                table: "AttBusinessTripRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AttCorrections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    DateFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    DateTo = table.Column<DateOnly>(type: "date", nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    Reason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    RevokedReason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    RevokedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    RevokedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DerivedPunchId = table.Column<Guid>(type: "uuid", nullable: true),
                    DerivedRequestId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_AttCorrections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttCorrectionAttachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CorrectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    BlobName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttCorrectionAttachments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttCorrectionAttachments_AttCorrections_CorrectionId",
                        column: x => x.CorrectionId,
                        principalTable: "AttCorrections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttCorrectionAttachments_CorrectionId",
                table: "AttCorrectionAttachments",
                column: "CorrectionId");

            migrationBuilder.CreateIndex(
                name: "IX_AttCorrections_TenantId_EmployeeId_DateFrom",
                table: "AttCorrections",
                columns: new[] { "TenantId", "EmployeeId", "DateFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_AttCorrections_TenantId_Status",
                table: "AttCorrections",
                columns: new[] { "TenantId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttCorrectionAttachments");

            migrationBuilder.DropTable(
                name: "AttCorrections");

            migrationBuilder.DropColumn(
                name: "CorrectionId",
                table: "AttPunchRecords");

            migrationBuilder.DropColumn(
                name: "ApprovalComment",
                table: "AttOutingRequests");

            migrationBuilder.DropColumn(
                name: "CorrectionId",
                table: "AttOutingRequests");

            migrationBuilder.DropColumn(
                name: "ApprovalComment",
                table: "AttMakeupRequests");

            migrationBuilder.DropColumn(
                name: "CorrectionId",
                table: "AttMakeupRequests");

            migrationBuilder.DropColumn(
                name: "ApprovalComment",
                table: "AttLeaveRequests");

            migrationBuilder.DropColumn(
                name: "CorrectionId",
                table: "AttLeaveRequests");

            migrationBuilder.DropColumn(
                name: "ApprovalComment",
                table: "AttBusinessTripRequests");

            migrationBuilder.DropColumn(
                name: "CorrectionId",
                table: "AttBusinessTripRequests");
        }
    }
}

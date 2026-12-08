using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class AddBulkImportTask : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttBulkImportTasks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    Month = table.Column<DateOnly>(type: "date", nullable: true),
                    AutoRecalculate = table.Column<bool>(type: "boolean", nullable: false),
                    StartImmediately = table.Column<bool>(type: "boolean", nullable: false),
                    StopReason = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    WaitTimedOut = table.Column<bool>(type: "boolean", nullable: false),
                    ImportsFinishedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    WaitingSinceUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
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
                    table.PrimaryKey("PK_AttBulkImportTasks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttBulkImportTaskFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    BulkImportTaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    UploadIndex = table.Column<int>(type: "integer", nullable: false),
                    FileName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Length = table.Column<long>(type: "bigint", nullable: false),
                    BlobName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Recognition = table.Column<int>(type: "integer", nullable: true),
                    SheetNames = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    UnusedSheets = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    Message = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttBulkImportTaskFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttBulkImportTaskFiles_AttBulkImportTasks_BulkImportTaskId",
                        column: x => x.BulkImportTaskId,
                        principalTable: "AttBulkImportTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AttBulkImportTaskIssues",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    BulkImportTaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    RowNo = table.Column<int>(type: "integer", nullable: true),
                    ExternalRecordId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Account = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Message = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttBulkImportTaskIssues", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttBulkImportTaskIssues_AttBulkImportTasks_BulkImportTaskId",
                        column: x => x.BulkImportTaskId,
                        principalTable: "AttBulkImportTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AttBulkImportTaskItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    BulkImportTaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileId = table.Column<Guid>(type: "uuid", nullable: false),
                    PartIndex = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Sheet = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    AuxiliarySheets = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    Warning = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    ExecutionOrder = table.Column<int>(type: "integer", nullable: false),
                    Excluded = table.Column<bool>(type: "boolean", nullable: false),
                    Previewed = table.Column<bool>(type: "boolean", nullable: false),
                    PreviewFailure = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    TotalRows = table.Column<int>(type: "integer", nullable: false),
                    DataFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    DataTo = table.Column<DateOnly>(type: "date", nullable: true),
                    ParseErrorCount = table.Column<int>(type: "integer", nullable: false),
                    LatestCompletedLocal = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    DominantMonth = table.Column<DateOnly>(type: "date", nullable: true),
                    PreviewBatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    RosterPreviewFailure = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    Outcome = table.Column<int>(type: "integer", nullable: false),
                    FailureMessage = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttBulkImportTaskItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttBulkImportTaskItems_AttBulkImportTasks_BulkImportTaskId",
                        column: x => x.BulkImportTaskId,
                        principalTable: "AttBulkImportTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AttBulkImportTaskPeriods",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    BulkImportTaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    PeriodCode = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    DateFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    DateTo = table.Column<DateOnly>(type: "date", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: true),
                    Skip = table.Column<int>(type: "integer", nullable: true),
                    ErrorCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttBulkImportTaskPeriods", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttBulkImportTaskPeriods_AttBulkImportTasks_BulkImportTaskId",
                        column: x => x.BulkImportTaskId,
                        principalTable: "AttBulkImportTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttBulkImportTaskFiles_BulkImportTaskId",
                table: "AttBulkImportTaskFiles",
                column: "BulkImportTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_AttBulkImportTaskIssues_BulkImportTaskId",
                table: "AttBulkImportTaskIssues",
                column: "BulkImportTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_AttBulkImportTaskItems_BulkImportTaskId",
                table: "AttBulkImportTaskItems",
                column: "BulkImportTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_AttBulkImportTaskPeriods_BulkImportTaskId",
                table: "AttBulkImportTaskPeriods",
                column: "BulkImportTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_AttBulkImportTasks_TenantId_CreationTime",
                table: "AttBulkImportTasks",
                columns: new[] { "TenantId", "CreationTime" });

            migrationBuilder.CreateIndex(
                name: "IX_AttBulkImportTasks_TenantId_Status",
                table: "AttBulkImportTasks",
                columns: new[] { "TenantId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttBulkImportTaskFiles");

            migrationBuilder.DropTable(
                name: "AttBulkImportTaskIssues");

            migrationBuilder.DropTable(
                name: "AttBulkImportTaskItems");

            migrationBuilder.DropTable(
                name: "AttBulkImportTaskPeriods");

            migrationBuilder.DropTable(
                name: "AttBulkImportTasks");
        }
    }
}

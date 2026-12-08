using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Backfill_UnboundAccount_UnboundByHr : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 被 HR 解绑挡住、尚未重新绑定的账号改记「HR 解绑过」（Reason 5）；Status 2 = Bound
            migrationBuilder.Sql(@"
UPDATE ""AttUnboundAccounts""
SET ""Reason"" = 5
WHERE ""AutoBindBlocked"" = TRUE AND ""Status"" <> 2 AND NOT ""IsDeleted"";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 留空：回填前各行的原因已被覆盖，无从逐行还原
        }
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class ClearInactiveHolidayCalendarDefaults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 停用的日历不再是默认：存量里「停用了还标默认」的会占住每年一本默认的唯一索引，让同年再设默认失败
            migrationBuilder.Sql("UPDATE \"AttHolidayCalendars\" SET \"IsDefault\" = false WHERE \"IsActive\" = false AND \"IsDefault\" = true;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 不还原：迁移后无法分辨哪些停用日历原先标着默认，而且还原出的正是要清掉的脏数据
        }
    }
}

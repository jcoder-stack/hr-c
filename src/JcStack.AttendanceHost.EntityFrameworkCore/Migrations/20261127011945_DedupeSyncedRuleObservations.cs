using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class DedupeSyncedRuleObservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 同步批次每次都把整段日子的规则归属重新写一遍，绝大多数与这一天的上一条观测相同，硬删掉。
            // 只删同步批次、且上一条也来自同步批次的行：上传批次能回滚，回滚要靠逐批保留的观测退回去；
            // 上一条是上传时，这条同步观测是上传被回滚后这一天剩下的依据。
            // Origin = 1 为 ImportBatchOrigin.Sync；已软删除的行（被回滚的上传批次）不参与比较。
            migrationBuilder.Sql(@"
DELETE FROM ""AttEmployeeRuleObservations"" o
USING (
    SELECT x.""Id"",
           b.""Origin"" AS origin,
           x.""RuleName"" AS rule_name,
           x.""WeComRuleId"" AS rule_id,
           LAG(b.""Origin"") OVER w AS prev_origin,
           LAG(x.""RuleName"") OVER w AS prev_rule_name,
           LAG(x.""WeComRuleId"") OVER w AS prev_rule_id,
           ROW_NUMBER() OVER w AS seq
    FROM ""AttEmployeeRuleObservations"" x
    JOIN ""AttImportBatches"" b ON b.""Id"" = x.""ImportBatchId""
    WHERE NOT x.""IsDeleted""
    WINDOW w AS (PARTITION BY x.""TenantId"", x.""EmployeeId"", x.""Date"" ORDER BY x.""CreationTime"", x.""Id"")
) d
WHERE o.""Id"" = d.""Id""
  AND d.seq > 1
  AND d.origin = 1
  AND d.prev_origin = 1
  AND d.rule_name = d.prev_rule_name
  AND d.rule_id IS NOT DISTINCT FROM d.prev_rule_id;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}

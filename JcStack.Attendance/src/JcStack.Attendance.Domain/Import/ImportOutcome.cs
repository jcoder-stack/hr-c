namespace JcStack.Attendance.Import;

public sealed record ImportOutcome(int RowNo, ImportAction Action, string? ExternalRecordId, string? EmployeeExternalId, string? Message, bool ForceReport = false,
    ImportSkipReason SkipReason = ImportSkipReason.Unspecified)
{
    /// <summary>需要持久化到报告的结果；Created/Updated/Skipped 只计数不落库，ForceReport 的例外是要让操作者看到原因的行（封账跳过、旧导出跳过、状态被恢复）。</summary>
    public ImportRowOutcome? ReportOutcome => Action switch
    {
        ImportAction.Failed => ImportRowOutcome.Failed,
        ImportAction.Revoked => ImportRowOutcome.Revoked,
        ImportAction.Warning => ImportRowOutcome.Warning,
        ImportAction.Created or ImportAction.Updated when ForceReport => ImportRowOutcome.Warning,
        ImportAction.Skipped when ForceReport => ImportRowOutcome.Skipped,
        _ => null
    };
}

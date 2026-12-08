namespace JcStack.Attendance.Import;

/// <summary>阻止项给 HR 看的说明，拼进「不能开始」的提示里；与前端预览页的文字一致。</summary>
public static class BulkImportBlockerText
{
    public static string Of(BulkImportBlocker blocker) => blocker switch
    {
        BulkImportBlocker.NothingToImport => "没有可导入的文件",
        BulkImportBlocker.MultipleRosters => "HR 花名册多于一份，请移出多余的",
        BulkImportBlocker.MonthMissing => "本批有 HR 花名册，请选择所属月份",
        BulkImportBlocker.RosterPreviewFailed => "HR 花名册试运行失败，请检查文件",
        BulkImportBlocker.RosterNeverImported => "还没有导入过 HR 花名册，本批也没有，请先加入花名册",
        _ => blocker.ToString()
    };
}

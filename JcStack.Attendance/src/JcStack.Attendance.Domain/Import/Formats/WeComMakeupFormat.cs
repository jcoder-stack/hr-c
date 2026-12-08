using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

[ExposeServices(typeof(IImportFileFormat))]
public class WeComMakeupFormat : WeComApprovalFormatBase<MakeupRow>, ITransientDependency
{
    private static class Col { public const string Date = "补卡日期", Slot = "补卡班次", Time = "补卡时间", Reason = "补卡事由"; }

    public override ImportKind Kind => ImportKind.Makeup;
    public override string Name => "WeCom.Makeup.2026-08";
    protected override string SheetName => "假勤管理-打卡补卡";
    protected override string ReasonColumn => Col.Reason;
    protected override string[] BodyRequired => new[] { Col.Date, Col.Time };

    protected override string? ParseBody(WeComSheetRow r, ApprovalHead head, out MakeupRow? row)
    {
        row = null;
        if (!WeComTimeParser.TryParseDate(r.Get(Col.Date), out var date)) return $"补卡日期无法解析：{r.Get(Col.Date)}";
        if (!WeComTimeParser.TryParseDateTime(r.Get(Col.Time), out var punch)) return $"补卡时间无法解析：{r.Get(Col.Time)}";
        var slot = (r.Get(Col.Slot) ?? "").Trim();
        var slotText = slot.Length == 0 || slot == "--" ? null : slot;
        row = new MakeupRow(head, date, WeComPunchStatus.MakeupSideOf(slotText), slotText, punch);
        return null;
    }
}

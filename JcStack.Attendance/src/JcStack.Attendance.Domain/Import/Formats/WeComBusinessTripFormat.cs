using JcStack.Attendance.Import.Parsing;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

[ExposeServices(typeof(IImportFileFormat))]
public class WeComBusinessTripFormat : WeComApprovalFormatBase<BusinessTripRow>, ITransientDependency
{
    private static class Col { public const string Reason = "出差事由", Place = "出差地点", Duration = "出差时长"; }

    public override ImportKind Kind => ImportKind.BusinessTrip;
    public override string Name => "WeCom.BusinessTrip.2026-08";
    protected override string SheetName => "假勤管理-出差";
    protected override string ReasonColumn => Col.Reason;
    protected override string[] BodyRequired => new[] { Common.StartTime, Common.EndTime, Col.Duration };

    protected override string? ParseBody(WeComSheetRow r, ApprovalHead head, out BusinessTripRow? row)
    {
        row = null;
        if (!WeComTimeParser.TryParseHalfDay(r.Get(Common.StartTime), out var sd, out var sp) || !WeComTimeParser.TryParseHalfDay(r.Get(Common.EndTime), out var ed, out var ep))
            return $"出差起止须为「日期 上午/下午」：{r.Get(Common.StartTime)} ~ {r.Get(Common.EndTime)}";
        if (ed < sd || (ed == sd && ep < sp)) return "结束早于开始";
        if (!WeComTimeParser.TryParseDuration(r.Get(Col.Duration), out var dur, out var unit)) return $"出差时长无法解析：{r.Get(Col.Duration)}";
        row = new BusinessTripRow(head, sd, sp, ed, ep, r.Get(Col.Place), r.Get(Col.Duration)!, dur, unit);
        return null;
    }
}

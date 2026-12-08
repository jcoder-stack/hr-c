using System;
using JcStack.Attendance.Import.Parsing;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

[ExposeServices(typeof(IImportFileFormat))]
public class WeComOutingFormat : WeComApprovalFormatBase<OutingRow>, ITransientDependency
{
    private static class Col { public const string Reason = "外出事由", Place = "外出地点", Duration = "外出时长"; }

    public override ImportKind Kind => ImportKind.Outing;
    public override string Name => "WeCom.Outing.2026-08";
    protected override string SheetName => "假勤管理-外出";
    protected override string ReasonColumn => Col.Reason;
    protected override string[] BodyRequired => new[] { Common.StartTime, Common.EndTime, Col.Duration };

    protected override string? ParseBody(WeComSheetRow r, ApprovalHead head, out OutingRow? row)
    {
        row = null;
        if (!WeComTimeParser.TryParseDateTime(r.Get(Common.StartTime), out var sl) || !WeComTimeParser.TryParseDateTime(r.Get(Common.EndTime), out var el))
            return $"起止时间无法解析：{r.Get(Common.StartTime)} ~ {r.Get(Common.EndTime)}";
        if (el <= sl) return "结束时间不晚于开始时间";
        if (!WeComTimeParser.TryParseDuration(r.Get(Col.Duration), out var dur, out var unit)) return $"外出时长无法解析：{r.Get(Col.Duration)}";
        row = new OutingRow(head, sl, el, r.Get(Col.Place), r.Get(Col.Duration)!, dur, unit);
        return null;
    }
}

using System;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

[ExposeServices(typeof(IImportFileFormat))]
public class WeComLeaveFormat : WeComApprovalFormatBase<LeaveRow>, ITransientDependency
{
    private static class Col { public const string Category = "请假类别", LeaveType = "请假类型", Duration = "请假时长", Reason = "请假事由"; }

    public override ImportKind Kind => ImportKind.Leave;
    public override string Name => "WeCom.Leave.2026-08";
    protected override string SheetName => "假勤管理-请假";
    protected override string ReasonColumn => Col.Reason;
    protected override string[] BodyRequired => new[] { Col.LeaveType, Common.StartTime, Common.EndTime, Col.Duration };

    protected override string? ParseBody(WeComSheetRow r, ApprovalHead head, out LeaveRow? row)
    {
        row = null;
        var typeText = r.Get(Col.LeaveType);
        if (string.IsNullOrEmpty(typeText)) return "请假类型为空";
        if (!WeComTimeParser.TryParseDuration(r.Get(Col.Duration), out var dur, out var unit)) return $"请假时长无法解析：{r.Get(Col.Duration)}";

        var startText = r.Get(Common.StartTime); var endText = r.Get(Common.EndTime);
        if (WeComTimeParser.TryParseDateTime(startText, out var sl) && WeComTimeParser.TryParseDateTime(endText, out var el))
        {
            if (el <= sl) return "结束时间不晚于开始时间";
            row = new LeaveRow(head, r.Get(Col.Category), typeText, RequestGranularity.Hourly, DateOnly.FromDateTime(sl), DateOnly.FromDateTime(el), null, null, sl, el, r.Get(Col.Duration)!, dur, unit);
            return null;
        }
        if (WeComTimeParser.TryParseHalfDay(startText, out var sd, out var sp) && WeComTimeParser.TryParseHalfDay(endText, out var ed, out var ep))
        {
            if (ed < sd || (ed == sd && ep < sp)) return "结束早于开始";
            row = new LeaveRow(head, r.Get(Col.Category), typeText, RequestGranularity.HalfDay, sd, ed, sp, ep, null, null, r.Get(Col.Duration)!, dur, unit);
            return null;
        }
        return $"起止时间格式不一致或无法解析：{startText} ~ {endText}";
    }
}

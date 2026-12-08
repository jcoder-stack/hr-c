using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class WeComLeaveFormat_Tests
{
    private static ApprovalParseResult<LeaveRow> Parse(string file)
    {
        using var stream = File.OpenRead(FixturePaths.WeCom(file));
        return new WeComLeaveFormat().Parse(new MiniExcelWeComFileReader(), stream);
    }

    [Fact]
    public void Should_Parse_Hourly_And_HalfDay_Rows_And_Report_Mixed_Format()
    {
        var result = Parse("leave.xlsx");

        result.Rows.Count.ShouldBe(7);           // 8 行中 007 起止格式混用 → Errors
        result.Errors.ShouldHaveSingleItem().ExternalRecordId.ShouldBe("202608010007");

        var hourly = result.Rows.First(r => r.Head.ExternalRecordId == "202608010001");
        hourly.Granularity.ShouldBe(RequestGranularity.Hourly);
        hourly.StartLocal.ShouldBe(new DateTime(2026, 8, 5, 8, 0, 0));
        hourly.EndLocal.ShouldBe(new DateTime(2026, 8, 5, 17, 30, 0));
        hourly.DateFrom.ShouldBe(new DateOnly(2026, 8, 5));
        hourly.StatedText.ShouldBe("8小时"); hourly.StatedDuration.ShouldBe(8m); hourly.StatedUnit.ShouldBe(DurationUnit.Hours);
        hourly.Head.Status.ShouldBe(WeComApprovalStatus.Approved);
        hourly.LeaveTypeText.ShouldBe("事假");

        var half = result.Rows.Single(r => r.Head.ExternalRecordId == "202608010002");
        half.Granularity.ShouldBe(RequestGranularity.HalfDay);
        half.DateFrom.ShouldBe(new DateOnly(2026, 8, 10)); half.StartPart.ShouldBe(DayPart.Morning);
        half.DateTo.ShouldBe(new DateOnly(2026, 8, 11)); half.EndPart.ShouldBe(DayPart.Afternoon);

        result.Rows.Single(r => r.Head.ExternalRecordId == "202608010003").Head.Status.ShouldBe(WeComApprovalStatus.RevokedAfterApproval);
        result.Rows.Single(r => r.Head.ExternalRecordId == "202608010006").Head.Status.ShouldBe(WeComApprovalStatus.Rejected);
        result.Rows.Count(r => r.Head.ExternalRecordId == "202608010001").ShouldBe(2);   // 重复编号由 importer 处理，格式层照单全收
    }

    /// <summary>「审批流程」是可选列，只在部分导出模板里有，不进必需列。</summary>
    private sealed class OneRowReader : IWeComFileReader
    {
        private readonly WeComSheet _sheet;
        public OneRowReader(WeComSheet sheet) => _sheet = sheet;
        public IReadOnlyList<string> GetSheetNames(Stream stream) => new[] { _sheet.Name };
        public WorkbookSignature ReadSignature(Stream stream, int maxScanRows = 10) => throw new NotSupportedException();
        public WeComSheet ReadSheet(Stream stream, string sheetName, IReadOnlyCollection<string> requiredColumns, bool twoRowHeader = false) => _sheet;
    }

    [Fact]
    public void Should_Read_The_Approval_Flow_Column_As_Approval_Comment()
    {
        var cells = new Dictionary<string, string?>
        {
            ["审批编号"] = "R-1", ["申请人账号"] = "u001", ["当前审批状态"] = "已驳回",
            ["请假类型"] = "事假", ["开始时间"] = "2026/8/5 08:00", ["结束时间"] = "2026/8/5 17:30", ["请假时长"] = "8小时",
            ["审批流程"] = "王经理 驳回：当天有客户来访"
        };
        var sheet = new WeComSheet("假勤管理-请假", Array.Empty<string>(), cells.Keys.ToList(), new[] { new WeComSheetRow(1, cells) });

        var result = new WeComLeaveFormat().Parse(new OneRowReader(sheet), Stream.Null);

        var row = result.Rows.ShouldHaveSingleItem();
        row.Head.Status.ShouldBe(WeComApprovalStatus.Rejected);
        row.Head.ApprovalComment.ShouldBe("王经理 驳回：当天有客户来访");
    }
}

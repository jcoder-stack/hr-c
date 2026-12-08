using System.Collections.Generic;
using System.IO;
using JcStack.Attendance.Import.Parsing;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class ImportFormatRegistry_Tests
{
    private static ImportFormatRegistry Registry() => new(
        new IImportFileFormat[] { new WeComPunchFormat(), new WeComLeaveFormat(), new WeComOutingFormat(), new WeComBusinessTripFormat(), new WeComMakeupFormat(), new WeComRosterFormat(), new WeComTerminationFormat(), new WeComTagFormat(), new HrRosterFormat() },
        new MiniExcelWeComFileReader());

    [Theory]
    [InlineData("punch.xlsx", ImportKind.Punch, "WeCom.Punch.2026-08")]
    [InlineData("leave.xlsx", ImportKind.Leave, "WeCom.Leave.2026-08")]
    [InlineData("outing.xlsx", ImportKind.Outing, "WeCom.Outing.2026-08")]
    [InlineData("business-trip.xlsx", ImportKind.BusinessTrip, "WeCom.BusinessTrip.2026-08")]
    [InlineData("makeup.xlsx", ImportKind.Makeup, "WeCom.Makeup.2026-08")]
    [InlineData("roster.xlsx", ImportKind.Roster, "WeCom.Roster")]
    [InlineData("termination.xlsx", ImportKind.Termination, "WeCom.Termination")]
    [InlineData("tag.xlsx", ImportKind.Tag, "WeCom.Tag")]
    [InlineData("hr-roster.xlsx", ImportKind.HrRoster, "Hr.Roster")]
    public void Should_Pick_Format_By_Workbook_Signature(string file, ImportKind kind, string expectedName)
    {
        using var stream = File.OpenRead(FixturePaths.WeCom(file));
        Registry().Resolve<ImportParseResultBase>(kind, stream).Name.ShouldBe(expectedName);
    }

    [Fact]
    public void Should_Explain_Expectation_When_File_Does_Not_Match_Kind()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("leave.xlsx"));
        var ex = Should.Throw<BusinessException>(() => Registry().Resolve<PunchParseResult>(ImportKind.Punch, stream));
        ex.Code.ShouldBe(AttendanceErrorCodes.ImportFileFormatInvalid);
        ex.Data["Reason"]!.ToString()!.ShouldContain("打卡详情");
        ex.Data["Reason"]!.ToString()!.ShouldContain("假勤管理-请假");   // 实际 sheet 也列出来，便于定位
    }

    /// <summary>签名扫描的是每个 sheet 前若干行的原始单元格文本（可能是员工姓名、请假事由等真实数据），
    /// 格式不匹配的报错只该指路（哪些 sheet、缺什么列），不该把这些文本抄进异常回显给前端。</summary>
    [Fact]
    public void Should_Not_Echo_Scanned_Cell_Text_In_Reason()
    {
        var signature = new WorkbookSignature(
            new[] { "无关表" },
            new Dictionary<string, IReadOnlyList<string>> { ["无关表"] = new[] { "张三", "请假事由：家中有事" } });
        var registry = new ImportFormatRegistry(new IImportFileFormat[] { new WeComPunchFormat() }, new FixedSignatureReader(signature));

        var ex = Should.Throw<BusinessException>(() => registry.Resolve<PunchParseResult>(ImportKind.Punch, Stream.Null));

        var reason = ex.Data["Reason"]!.ToString()!;
        reason.ShouldContain("无关表");
        reason.ShouldNotContain("张三");
        reason.ShouldNotContain("请假事由：家中有事");
    }

    private sealed class FixedSignatureReader : IWeComFileReader
    {
        private readonly WorkbookSignature _signature;
        public FixedSignatureReader(WorkbookSignature signature) => _signature = signature;

        public IReadOnlyList<string> GetSheetNames(Stream stream) => _signature.SheetNames;
        public WorkbookSignature ReadSignature(Stream stream, int maxScanRows = 10) => _signature;
        public WeComSheet ReadSheet(Stream stream, string sheetName, IReadOnlyCollection<string> requiredColumns, bool twoRowHeader = false)
            => throw new System.NotSupportedException();
    }
}

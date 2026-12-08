using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Punch;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class WeComPunchFormat_Tests
{
    private static PunchParseResult Parse(string file)
    {
        using var stream = File.OpenRead(FixturePaths.WeCom(file));
        return new WeComPunchFormat().Parse(new MiniExcelWeComFileReader(), stream);
    }

    [Fact]
    public void Should_Parse_Detail_Rows_And_Summary_Snapshots_Of_The_Fixture()
    {
        var result = Parse("punch.xlsx");

        result.Errors.ShouldBeEmpty();
        result.Rows.Count.ShouldBe(22);
        result.Rows.Count(r => r.HasPunch).ShouldBe(16);
        result.DeclaredUtcOffsetHours.ShouldBe(8);

        // 次日打卡与外出打卡
        var night = result.Rows.Single(r => r.Account == "u003" && r.PunchTypeText == "下班" && r.NextDay && r.Time == new TimeSpan(2, 3, 0));
        night.LocalPunchTime.ShouldBe(new DateTime(2026, 8, 4, 2, 3, 0));
        result.Rows.Single(r => r.PunchTypeText == "外出打卡").IsOuting.ShouldBeTrue();
        result.Rows.First(r => r.Account == "u001").DepartmentPath.ShouldBe("测试公司/中心A/部门B/组C");

        // 可选的假勤申请列
        result.Rows.Single(r => r.Account == "u001" && r.Date == new DateOnly(2026, 8, 4) && r.Time == new TimeSpan(18, 0, 0))
            .RequestText.ShouldBe("补卡申请（08-04 18:00）");
        result.Rows.First(r => r.Account == "u003").RequestText.ShouldBeNull();

        // 概况页两行表头里的规则快照
        result.Snapshots.Count.ShouldBe(6);
        var latest = result.Snapshots.Where(s => s.Account == "u001").MaxBy(s => s.Date)!;
        latest.Date.ShouldBe(new DateOnly(2026, 8, 5));
        latest.RuleName.ShouldBe("考勤组2");
        latest.ShiftText.ShouldBe("08:00-11:50、13:20-17:30");
    }

    [Fact]
    public void Should_Throw_FormatInvalid_When_Detail_Sheet_Missing()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("leave.xlsx"));
        Should.Throw<BusinessException>(() => new WeComPunchFormat().Parse(new MiniExcelWeComFileReader(), stream))
            .Code.ShouldBe(AttendanceErrorCodes.ImportFileFormatInvalid);
    }

    [Fact]
    public void Should_Parse_When_Request_Column_Absent()
    {
        var result = new WeComPunchFormat().Parse(new SheetWithoutRequestColumn(), Stream.Null);

        result.Errors.ShouldBeEmpty();
        result.Rows.Single().RequestText.ShouldBeNull();
    }

    [Fact]
    public void Raw_Rows_Keep_Every_Column_Of_Both_Sheets()
    {
        var result = Parse("punch.xlsx");
        var raw = result.RawRows!;

        // 没打卡的槽位也要留：HR 对照时正要看企微给它写了什么状态
        var detail = raw.Where(r => r.Sheet == WeComRawSheet.Detail).ToList();
        detail.Count.ShouldBe(result.Rows.Count);
        detail.First().Cells.Select(c => c.Name).ShouldContain("打卡地点");
        detail.First().Cells.Select(c => c.Name).ShouldContain("打卡设备");
        detail.First().Cells.Select(c => c.Name).ShouldContain("备注图片");

        // 两行表头里重名的列都在，靠分组分开
        var summary = raw.First(r => r.Sheet == WeComRawSheet.Summary);
        summary.Cells.Count(c => c.Name == "打卡时间").ShouldBeGreaterThan(1);
        summary.Cells.Where(c => c.Name == "打卡时间").Select(c => c.Group).Distinct().Count().ShouldBe(summary.Cells.Count(c => c.Name == "打卡时间"));
        summary.Cells.Single(c => c.Name == "账号").Group.ShouldBeNull();
        summary.Cells.Single(c => c.Name == "部门").Group.ShouldBe("基础信息");
    }

    [Fact]
    public void Raw_Table_Takes_The_Union_Of_Columns_Across_Files()
    {
        var august = new WeComRawPunchRow(Guid.NewGuid(), null, Guid.NewGuid(), WeComRawSheet.Summary, "u1", new DateOnly(2026, 8, 31), 1,
            new[] { new WeComRawCell(null, "时间", "08-31"), new WeComRawCell("假勤统计", "年假(小时)", "8") });
        var september = new WeComRawPunchRow(Guid.NewGuid(), null, Guid.NewGuid(), WeComRawSheet.Summary, "u1", new DateOnly(2026, 9, 1), 1,
            new[] { new WeComRawCell(null, "时间", "09-01"), new WeComRawCell("假勤统计", "婚假(天)", "1") });

        var table = WeComRawTable.From(new[] { september, august });

        table.Columns.Select(c => c.Name).ShouldBe(new[] { "时间", "年假(小时)", "婚假(天)" });
        table.Rows[0].Cells.Select(c => c?.Value).ShouldBe(new[] { "08-31", "8", null });
        table.Rows[1].Cells.Select(c => c?.Value).ShouldBe(new[] { "09-01", null, "1" });
    }

    [Fact]
    public void Raw_Rows_Keep_The_Colors_And_External_Links_Of_The_File()
    {
        using var stream = StyledWorkbook.Create();

        var row = new WeComPunchFormat().Parse(new MiniExcelWeComFileReader(), stream).RawRows!.Single(r => r.Account == "u001");
        var cell = (string name) => row.Cells.Single(c => c.Name == name);

        // 表头与数据之间隔着空行，样式也要对上正确的行
        cell("打卡状态").Tone.ShouldBe(WeComCellTone.Danger);
        cell("打卡地点").Tone.ShouldBe(WeComCellTone.Danger);
        cell("打卡类型").Tone.ShouldBeNull();
        cell("假勤申请").Link.ShouldBe("https://work.weixin.qq.com/approval/1");
        cell("假勤申请").Tone.ShouldBeNull();

        var other = new WeComPunchFormat().Parse(new MiniExcelWeComFileReader(), stream).RawRows!.Single(r => r.Account == "u002");
        other.Cells.Single(c => c.Name == "打卡状态").Tone.ShouldBe(WeComCellTone.Muted);
        other.Cells.Single(c => c.Name == "打卡地点").Tone.ShouldBeNull();
        // 指向文件内另一张表的链接离开文件没有意义
        other.Cells.Single(c => c.Name == "假勤申请").Link.ShouldBeNull();
    }

    /// <summary>字体 1 红、2 灰、3 黑无底；格式 1 红字、2 灰字灰底、3 黑字。</summary>
    private static class StyledWorkbook
    {
        private static string Row(int no, params (string Col, string Text, int Style)[] cells)
            => $"<row r=\"{no}\">" + string.Concat(cells.Select(c => $"<c r=\"{c.Col}{no}\" s=\"{c.Style}\" t=\"inlineStr\"><is><t>{c.Text}</t></is></c>")) + "</row>";

        public static MemoryStream Create()
        {
            const string ns = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
            var sheet = $"<worksheet {ns}><sheetData>"
                + Row(1, ("A", "日期", 0), ("B", "账号", 0), ("C", "打卡类型", 0), ("D", "实际打卡时间", 0), ("E", "打卡状态", 0), ("F", "打卡地点", 0), ("G", "假勤申请", 0))
                + Row(3, ("A", "2026/08/03 星期一", 3), ("B", "u001", 3), ("C", "上班", 3), ("D", "09:10", 3), ("E", "迟到70分钟", 1), ("F", "偏移", 1), ("G", "补卡申请", 3))
                + Row(4, ("A", "2026/08/03 星期一", 3), ("B", "u002", 3), ("C", "上班", 3), ("D", "08:00", 3), ("E", "失效", 2), ("F", "公司", 3), ("G", "查看", 3))
                + "</sheetData><hyperlinks><hyperlink ref=\"G3\" r:id=\"rId1\"/><hyperlink ref=\"G4\" r:id=\"rId2\"/></hyperlinks></worksheet>";
            var files = new Dictionary<string, string>
            {
                ["[Content_Types].xml"] = "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>",
                ["_rels/.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>",
                ["xl/workbook.xml"] = $"<workbook {ns}><sheets><sheet name=\"{WeComPunchFormat.DetailSheet}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
                ["xl/_rels/workbook.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>",
                ["xl/worksheets/sheet1.xml"] = sheet,
                ["xl/worksheets/_rels/sheet1.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"https://work.weixin.qq.com/approval/1\" TargetMode=\"External\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"#'概况'!A1\"/></Relationships>",
                ["xl/styles.xml"] = $"<styleSheet {ns}><fonts count=\"4\"><font><sz val=\"11\"/><color theme=\"1\"/></font><font><color rgb=\"FFDF5951\"/></font><font><color rgb=\"FF7F7F7F\"/></font><font><sz val=\"11\"/></font></fonts><fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFF2F2F2\"/></patternFill></fill></fills><cellXfs count=\"4\"><xf fontId=\"0\" fillId=\"0\"/><xf fontId=\"1\" fillId=\"0\"/><xf fontId=\"2\" fillId=\"2\"/><xf fontId=\"3\" fillId=\"0\"/></cellXfs></styleSheet>"
            };
            var stream = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (name, content) in files)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + content);
                }
            stream.Position = 0;
            return stream;
        }
    }

    private sealed class SheetWithoutRequestColumn : IWeComFileReader
    {
        private static readonly string[] Columns = { "日期", "账号", "姓名", "打卡类型", "实际打卡时间", "打卡状态" };
        private static readonly string?[] Values = { "2026/08/03 星期一", "u001", "张一", "上班", "07:58", "正常｜人脸识别" };

        public IReadOnlyList<string> GetSheetNames(Stream stream) => new[] { WeComPunchFormat.DetailSheet };

        public WorkbookSignature ReadSignature(Stream stream, int maxScanRows = 10) => throw new NotSupportedException();

        public WeComSheet ReadSheet(Stream stream, string sheetName, IReadOnlyCollection<string> requiredColumns, bool twoRowHeader = false)
        {
            var cells = Columns.Select((c, i) => (c, Values[i])).ToDictionary(x => x.c, x => x.Item2);
            return new WeComSheet(sheetName, Array.Empty<string>(), Columns, new[] { new WeComSheetRow(1, cells) });
        }
    }
}

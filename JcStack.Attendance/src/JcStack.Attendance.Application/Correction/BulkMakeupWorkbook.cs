using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using JcStack.Attendance.Correction.BulkMakeup;
using JcStack.Attendance.Settlement;

namespace JcStack.Attendance.Correction;

/// <summary>批量补卡表：「批量补卡」一天一行，「填写说明」逐列说明；列名与说明取自 <see cref="BulkMakeupSheet"/>。
/// 灰色是系统列，黄色是填写列；卡格按状态上色，「计入补卡次数」带「是 / 否」下拉。要填充色和数据验证，MiniExcel 给不了，直接写 OpenXML。</summary>
internal static class BulkMakeupWorkbook
{
    public enum CardCell { Missing, Punched, NotNeeded }

    /// <param name="Cards">按「第1段上班、第1段下班、第2段上班……」的列序，个数是段数的两倍。</param>
    public sealed record Row(IReadOnlyList<string> Leading, IReadOnlyList<(CardCell State, string Text)> Cards, string? CountAsMakeup, string? Remark);

    internal static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelUri = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = RelUri;
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    internal const int SystemHeader = 1, FillHeader = 2, SystemCell = 3, FillCell = 4, PunchedCell = 5, NotNeededCell = 6, NoteCell = 7;

    public static MemoryStream Write(IReadOnlyList<Row> rows, int segments)
        => Package(BulkMakeupSheet.SheetName, Sheet(rows, segments), Notes(BulkMakeupSheet.Notes));

    /// <summary>两张工作表的 xlsx：数据表与「填写说明」，共用同一套样式。</summary>
    internal static MemoryStream Package(string sheetName, XDocument sheet, XDocument notes)
    {
        var names = new[] { sheetName, BulkMakeupSheet.NotesSheetName };
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Save(zip, "[Content_Types].xml", new XDocument(new XElement(Types + "Types",
                new XElement(Types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(Types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(Types + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                new XElement(Types + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")),
                names.Select((_, i) => new XElement(Types + "Override", new XAttribute("PartName", $"/xl/worksheets/sheet{i + 1}.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))))));
            Save(zip, "_rels/.rels", new XDocument(new XElement(Relationships + "Relationships",
                new XElement(Relationships + "Relationship", new XAttribute("Id", "rId1"), new XAttribute("Type", RelUri + "/officeDocument"), new XAttribute("Target", "xl/workbook.xml")))));
            Save(zip, "xl/workbook.xml", new XDocument(new XElement(Main + "workbook", new XAttribute(XNamespace.Xmlns + "r", Rel),
                new XElement(Main + "sheets", names.Select((name, i) => new XElement(Main + "sheet", new XAttribute("name", name), new XAttribute("sheetId", i + 1), new XAttribute(Rel + "id", $"rId{i + 1}")))))));
            Save(zip, "xl/_rels/workbook.xml.rels", new XDocument(new XElement(Relationships + "Relationships",
                names.Select((_, i) => new XElement(Relationships + "Relationship", new XAttribute("Id", $"rId{i + 1}"), new XAttribute("Type", RelUri + "/worksheet"), new XAttribute("Target", $"worksheets/sheet{i + 1}.xml")))
                    .Append(new XElement(Relationships + "Relationship", new XAttribute("Id", $"rId{names.Length + 1}"), new XAttribute("Type", RelUri + "/styles"), new XAttribute("Target", "styles.xml"))))));
            Save(zip, "xl/styles.xml", Styles());
            Save(zip, "xl/worksheets/sheet1.xml", sheet);
            Save(zip, "xl/worksheets/sheet2.xml", notes);
        }
        stream.Position = 0;
        return stream;
    }

    private static XDocument Sheet(IReadOnlyList<Row> rows, int segments)
    {
        var headers = BulkMakeupSheet.Headers(segments);
        var leading = BulkMakeupSheet.LeadingColumns.Count;
        string Column(int i) => OvertimePivotSheet.ColumnName(i + 1);
        var countColumn = Column(headers.IndexOf(BulkMakeupSheet.CountAsMakeup));

        var sheetRows = new List<XElement>
        {
            RowOf(1, headers.Select((h, i) => Text(Column(i), 1, h, i < leading ? SystemHeader : FillHeader)))
        };
        for (var r = 0; r < rows.Count; r++)
        {
            var number = r + 2;
            var row = rows[r];
            var cells = row.Leading.Select((text, i) => Text(Column(i), number, text, SystemCell)).ToList();
            cells.AddRange(row.Cards.Select((card, i) => Text(Column(leading + i), number, card.Text, card.State switch
            {
                CardCell.Punched => PunchedCell,
                CardCell.NotNeeded => NotNeededCell,
                _ => FillCell
            })));
            cells.Add(Text(Column(leading + row.Cards.Count), number, row.CountAsMakeup ?? "", FillCell));
            cells.Add(Text(Column(leading + row.Cards.Count + 1), number, row.Remark ?? "", FillCell));
            sheetRows.Add(RowOf(number, cells));
        }

        XElement Col(int min, int max, double width) => new(Main + "col", new XAttribute("min", min), new XAttribute("max", max), new XAttribute("width", width), new XAttribute("customWidth", 1));
        var widths = new[] { 12d, 10, 20, 14, 12, 6, 26, 14, 36, 18, 26, 14 };
        var cols = widths.Select((w, i) => Col(i + 1, i + 1, w)).ToList();
        cols.Add(Col(leading + 1, leading + segments * 2, 13));
        cols.Add(Col(leading + segments * 2 + 1, leading + segments * 2 + 1, 12));
        cols.Add(Col(leading + segments * 2 + 2, leading + segments * 2 + 2, 30));

        return new XDocument(new XElement(Main + "worksheet",
            new XElement(Main + "sheetViews", new XElement(Main + "sheetView", new XAttribute("workbookViewId", 0),
                new XElement(Main + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"), new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
            new XElement(Main + "cols", cols),
            new XElement(Main + "sheetData", sheetRows),
            rows.Count == 0 ? null : new XElement(Main + "dataValidations", new XAttribute("count", 1),
                new XElement(Main + "dataValidation", new XAttribute("type", "list"), new XAttribute("allowBlank", 1), new XAttribute("showErrorMessage", 1),
                    new XAttribute("sqref", $"{countColumn}2:{countColumn}{rows.Count + 1}"),
                    new XElement(Main + "formula1", $"\"{BulkMakeupSheet.Yes},{BulkMakeupSheet.No}\"")))));
    }

    internal static XDocument Notes(IReadOnlyList<BulkMakeupNote> notes)
    {
        var rows = new List<XElement> { RowOf(1, new[] { Text("A", 1, "列名", SystemHeader), Text("B", 1, "谁填", SystemHeader), Text("C", 1, "必填", SystemHeader), Text("D", 1, "说明", SystemHeader) }) };
        rows.AddRange(notes.Select((n, i) => RowOf(i + 2, new[]
            { Text("A", i + 2, n.Column, NoteCell), Text("B", i + 2, n.Who, NoteCell), Text("C", i + 2, n.Required, NoteCell), Text("D", i + 2, n.Text, NoteCell) })));
        XElement Col(int index, double width) => new(Main + "col", new XAttribute("min", index), new XAttribute("max", index), new XAttribute("width", width), new XAttribute("customWidth", 1));
        return new XDocument(new XElement(Main + "worksheet",
            new XElement(Main + "cols", Col(1, 30), Col(2, 18), Col(3, 14), Col(4, 100)),
            new XElement(Main + "sheetData", rows)));
    }

    internal static XElement RowOf(int number, IEnumerable<XElement> cells) => new(Main + "row", new XAttribute("r", number), cells);

    internal static XElement Text(string column, int row, string text, int style)
        => text.Length == 0
            ? new XElement(Main + "c", new XAttribute("r", column + row), new XAttribute("s", style))
            : new XElement(Main + "c", new XAttribute("r", column + row), new XAttribute("s", style), new XAttribute("t", "inlineStr"),
                new XElement(Main + "is", new XElement(Main + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Clean(text))));

    /// <summary>XML 不允许的控制字符去掉，否则整个文件写不出来。</summary>
    private static string Clean(string text) => new(text.Where(ch => ch is '\t' or '\n' or '\r' || !char.IsControl(ch)).ToArray());

    private static XDocument Styles()
    {
        XElement Font(bool bold) => new(Main + "font", bold ? new XElement(Main + "b") : null, new XElement(Main + "sz", new XAttribute("val", 11)), new XElement(Main + "name", new XAttribute("val", "等线")));
        XElement Fill(string rgb) => new(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "solid"), new XElement(Main + "fgColor", new XAttribute("rgb", "FF" + rgb))));
        XElement Side(string name) => new(Main + name, new XAttribute("style", "thin"), new XElement(Main + "color", new XAttribute("rgb", "FFBFBFBF")));
        // 填写格用文本格式，HR 键入的 08:51 保持原样，不被表格软件改成小数
        XElement Xf(int font, int fill, bool text, bool wrap = false) => new(Main + "xf",
            new XAttribute("numFmtId", text ? 49 : 0), new XAttribute("fontId", font), new XAttribute("fillId", fill), new XAttribute("borderId", 1),
            new XAttribute("applyFont", 1), new XAttribute("applyFill", 1), new XAttribute("applyBorder", 1), new XAttribute("applyNumberFormat", 1), new XAttribute("applyAlignment", 1),
            new XElement(Main + "alignment", new XAttribute("vertical", wrap ? "top" : "center"), wrap ? new XAttribute("wrapText", 1) : null));
        return new XDocument(new XElement(Main + "styleSheet",
            new XElement(Main + "fonts", new XAttribute("count", 2), Font(false), Font(true)),
            new XElement(Main + "fills", new XAttribute("count", 8),
                new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "none"))),
                new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "gray125"))),
                Fill("BFBFBF"), Fill("FFD966"), Fill("EDEDED"), Fill("FFF2CC"), Fill("E2EFDA"), Fill("D9D9D9")),
            new XElement(Main + "borders", new XAttribute("count", 2),
                new XElement(Main + "border", new XElement(Main + "left"), new XElement(Main + "right"), new XElement(Main + "top"), new XElement(Main + "bottom"), new XElement(Main + "diagonal")),
                new XElement(Main + "border", Side("left"), Side("right"), Side("top"), Side("bottom"), new XElement(Main + "diagonal"))),
            new XElement(Main + "cellXfs", new XAttribute("count", 8),
                new XElement(Main + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0)),
                Xf(1, 2, text: false, wrap: true),
                Xf(1, 3, text: false, wrap: true),
                Xf(0, 4, text: true),
                Xf(0, 5, text: true),
                Xf(0, 6, text: true),
                Xf(0, 7, text: true),
                Xf(0, 0, text: false, wrap: true))));
    }

    private static void Save(ZipArchive zip, string path, XDocument document)
    {
        using var entry = zip.CreateEntry(path).Open();
        document.Save(entry, SaveOptions.DisableFormatting);
    }
}

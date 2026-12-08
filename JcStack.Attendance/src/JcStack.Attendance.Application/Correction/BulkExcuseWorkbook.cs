using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using JcStack.Attendance.Correction.BulkExcuse;
using JcStack.Attendance.Correction.BulkMakeup;
using JcStack.Attendance.Settlement;
using static JcStack.Attendance.Correction.BulkMakeupWorkbook;

namespace JcStack.Attendance.Correction;

/// <summary>批量豁免旷工表：「批量豁免旷工」一天一行，「填写说明」逐列说明；列名与说明取自 <see cref="BulkExcuseSheet"/>。
/// 灰色是系统列，黄色是填写列，「确认豁免」带「是」下拉；样式与打包沿用补卡表。</summary>
internal static class BulkExcuseWorkbook
{
    /// <param name="System">按 <see cref="BulkExcuseSheet.SystemColumns"/> 的列序。</param>
    public sealed record Row(IReadOnlyList<string> System);

    public static MemoryStream Write(IReadOnlyList<Row> rows, BulkMakeupNote gap)
        => Package(BulkExcuseSheet.SheetName, Sheet(rows), Notes(BulkExcuseSheet.Notes.Append(gap).ToList()));

    private static XDocument Sheet(IReadOnlyList<Row> rows)
    {
        var headers = BulkExcuseSheet.Headers;
        var system = BulkExcuseSheet.SystemColumns.Count;
        string Column(int i) => OvertimePivotSheet.ColumnName(i + 1);
        var confirmColumn = Column(system);

        var sheetRows = new List<XElement> { RowOf(1, headers.Select((h, i) => Text(Column(i), 1, h, i < system ? SystemHeader : FillHeader))) };
        for (var r = 0; r < rows.Count; r++)
        {
            var number = r + 2;
            var cells = rows[r].System.Select((text, i) => Text(Column(i), number, text, SystemCell)).ToList();
            cells.Add(Text(Column(system), number, "", FillCell));
            cells.Add(Text(Column(system + 1), number, "", FillCell));
            sheetRows.Add(RowOf(number, cells));
        }

        XElement Col(int index, double width) => new(Main + "col", new XAttribute("min", index), new XAttribute("max", index), new XAttribute("width", width), new XAttribute("customWidth", 1));
        var widths = new[] { 12d, 10, 20, 14, 12, 6, 26, 12, 22, 26, 28, 14, 12, 12, 10, 30 };

        return new XDocument(new XElement(Main + "worksheet",
            new XElement(Main + "sheetViews", new XElement(Main + "sheetView", new XAttribute("workbookViewId", 0),
                new XElement(Main + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"), new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
            new XElement(Main + "cols", widths.Select((w, i) => Col(i + 1, w))),
            new XElement(Main + "sheetData", sheetRows),
            rows.Count == 0 ? null : new XElement(Main + "dataValidations", new XAttribute("count", 1),
                new XElement(Main + "dataValidation", new XAttribute("type", "list"), new XAttribute("allowBlank", 1), new XAttribute("showErrorMessage", 1),
                    new XAttribute("sqref", $"{confirmColumn}2:{confirmColumn}{rows.Count + 1}"),
                    new XElement(Main + "formula1", $"\"{BulkExcuseSheet.Yes}\"")))));
    }
}

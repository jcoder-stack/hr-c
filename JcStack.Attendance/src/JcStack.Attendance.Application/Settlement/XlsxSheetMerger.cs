using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace JcStack.Attendance.Settlement;

/// <summary>把另一个工作簿的第一张工作表连同它的单元格样式并进目标工作簿。
/// MiniExcel 的多表写出不带自定义样式，按模板填充又只能出模板里的表；两者各出一份后在这里合成一个文件。
/// 只处理来源表用内联字符串、没有图片与公式引用的情况（模板填充的产物如此）。</summary>
internal static class XlsxSheetMerger
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string WorksheetRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet";
    private const string WorksheetContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";
    /// <summary>164 起才是自定义数字格式，之前的编号是内置格式。</summary>
    private const int FirstCustomNumFmtId = 164;

    /// <param name="index">新表在工作簿里的位置，从 0 起。</param>
    public static MemoryStream InsertFirstSheet(Stream target, Stream source, string sheetName, int index)
    {
        var result = new MemoryStream();
        target.CopyTo(result);
        using (var targetZip = new ZipArchive(result, ZipArchiveMode.Update, leaveOpen: true))
        using (var sourceZip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true))
        {
            var styles = Load(targetZip, "xl/styles.xml");
            var styleOffset = AppendStyles(styles.Root!, Load(sourceZip, "xl/styles.xml").Root!);
            Save(targetZip, "xl/styles.xml", styles);

            var sheet = Load(sourceZip, "xl/worksheets/sheet1.xml");
            foreach (var attribute in sheet.Descendants().SelectMany(e => e.Attributes()).Where(a => a.Name == "s" || (a.Name == "style" && a.Parent!.Name == Main + "col")).ToList())
                attribute.Value = (int.Parse(attribute.Value) + styleOffset).ToString();

            var workbook = Load(targetZip, "xl/workbook.xml");
            var sheets = workbook.Root!.Element(Main + "sheets")!;
            var number = sheets.Elements().Count() + 1;
            var relationId = "R" + Guid.NewGuid().ToString("N");
            var entry = new XElement(Main + "sheet", new XAttribute("name", sheetName),
                new XAttribute("sheetId", sheets.Elements().Max(s => (int)s.Attribute("sheetId")!) + 1), new XAttribute("state", "visible"), new XAttribute(Rel + "id", relationId));
            var after = sheets.Elements().ElementAtOrDefault(index);
            if (after != null) after.AddBeforeSelf(entry); else sheets.Add(entry);
            Save(targetZip, "xl/workbook.xml", workbook);

            var path = $"xl/worksheets/sheet{number}.xml";
            Save(targetZip, path, sheet);

            var relations = Load(targetZip, "xl/_rels/workbook.xml.rels");
            relations.Root!.Add(new XElement(PackageRel + "Relationship", new XAttribute("Type", WorksheetRelType), new XAttribute("Target", "/" + path), new XAttribute("Id", relationId)));
            Save(targetZip, "xl/_rels/workbook.xml.rels", relations);

            var types = Load(targetZip, "[Content_Types].xml");
            types.Root!.Add(new XElement(ContentTypes + "Override", new XAttribute("ContentType", WorksheetContentType), new XAttribute("PartName", "/" + path)));
            Save(targetZip, "[Content_Types].xml", types);
        }
        result.Position = 0;
        return result;
    }

    /// <summary>把第一张表里指定区域内写成文本的整数改成数值单元格，其余文本（如「--」）不动。
    /// 模板填充按属性类型定单元格类型：一列里既有数又有文本时属性只能是 object，整列会被写成文本，HR 复制出去没法求和。</summary>
    /// <param name="firstRow">数据起始行，从 1 起。</param>
    /// <param name="firstColumn">区域的首列与末列，从 1 起。</param>
    public static MemoryStream NumbersFromText(Stream workbook, int firstRow, int firstColumn, int lastColumn)
    {
        var result = new MemoryStream();
        workbook.CopyTo(result);
        using (var zip = new ZipArchive(result, ZipArchiveMode.Update, leaveOpen: true))
        {
            var sheet = Load(zip, "xl/worksheets/sheet1.xml");
            foreach (var cell in sheet.Descendants(Main + "c").ToList())
            {
                var reference = (string?)cell.Attribute("r") ?? "";
                var letters = new string(reference.TakeWhile(char.IsLetter).ToArray());
                var column = letters.Aggregate(0, (n, c) => n * 26 + (char.ToUpperInvariant(c) - 'A' + 1));
                if (column < firstColumn || column > lastColumn || !int.TryParse(reference.AsSpan(letters.Length), out var row) || row < firstRow) continue;
                var type = (string?)cell.Attribute("t");
                var text = type == "inlineStr" ? cell.Element(Main + "is")?.Element(Main + "t")?.Value : type == "str" ? cell.Element(Main + "v")?.Value : null;
                if (text == null || !int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)) continue;
                cell.Attribute("t")!.Remove();
                cell.RemoveNodes();
                cell.Add(new XElement(Main + "v", number));
            }
            Save(zip, "xl/worksheets/sheet1.xml", sheet);
        }
        result.Position = 0;
        return result;
    }

    /// <summary>把第一张表里指定单元格改成公式，单元格里原有的值留作公式的缓存值，不重算也能看到数。</summary>
    /// <param name="formulas">单元格引用（如 N4）→ 公式（不带等号）。</param>
    public static MemoryStream ApplyFormulas(Stream workbook, IReadOnlyDictionary<string, string> formulas)
    {
        var result = new MemoryStream();
        workbook.CopyTo(result);
        using (var zip = new ZipArchive(result, ZipArchiveMode.Update, leaveOpen: true))
        {
            var sheet = Load(zip, "xl/worksheets/sheet1.xml");
            foreach (var cell in sheet.Descendants(Main + "c").ToList())
            {
                if (!formulas.TryGetValue((string?)cell.Attribute("r") ?? "", out var formula)) continue;
                var type = (string?)cell.Attribute("t");
                var cached = type == "inlineStr" ? cell.Element(Main + "is")?.Element(Main + "t")?.Value : cell.Element(Main + "v")?.Value;
                var isNumber = decimal.TryParse(cached, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _);
                cell.Attribute("t")?.Remove();
                if (!isNumber) cell.SetAttributeValue("t", "str");
                cell.RemoveNodes();
                cell.Add(new XElement(Main + "f", formula));
                if (cached != null) cell.Add(new XElement(Main + "v", cached));
            }
            Save(zip, "xl/worksheets/sheet1.xml", sheet);
        }
        result.Position = 0;
        return result;
    }

    /// <summary>把来源的字体、填充、边框、数字格式与单元格格式接到目标样式表后面；返回来源单元格格式编号要加的偏移。</summary>
    private static int AppendStyles(XElement target, XElement source)
    {
        var fontOffset = AppendList(target, source, "fonts", "font");
        var fillOffset = AppendList(target, source, "fills", "fill");
        var borderOffset = AppendList(target, source, "borders", "border");

        var numFmts = Section(target, "numFmts");
        var nextId = Math.Max(FirstCustomNumFmtId, numFmts.Elements().Select(e => (int)e.Attribute("numFmtId")! + 1).DefaultIfEmpty(FirstCustomNumFmtId).Max());
        var numFmtIds = new Dictionary<int, int>();
        foreach (var format in source.Element(Main + "numFmts")?.Elements() ?? Enumerable.Empty<XElement>())
        {
            numFmtIds[(int)format.Attribute("numFmtId")!] = nextId;
            numFmts.Add(new XElement(Main + "numFmt", new XAttribute("numFmtId", nextId++), new XAttribute("formatCode", (string)format.Attribute("formatCode")!)));
        }
        numFmts.SetAttributeValue("count", numFmts.Elements().Count());

        var cellXfs = Section(target, "cellXfs");
        var offset = cellXfs.Elements().Count();
        foreach (var xf in source.Element(Main + "cellXfs")!.Elements())
        {
            var copy = new XElement(xf);
            Shift(copy, "fontId", fontOffset); Shift(copy, "fillId", fillOffset); Shift(copy, "borderId", borderOffset);
            if (copy.Attribute("numFmtId") is { } numFmt && numFmtIds.TryGetValue((int)numFmt, out var mapped)) numFmt.Value = mapped.ToString();
            // 来源的命名样式没有带过来，一律挂到目标的默认样式上
            copy.SetAttributeValue("xfId", 0);
            cellXfs.Add(copy);
        }
        cellXfs.SetAttributeValue("count", cellXfs.Elements().Count());
        return offset;
    }

    private static int AppendList(XElement target, XElement source, string listName, string itemName)
    {
        var list = Section(target, listName);
        var offset = list.Elements().Count();
        foreach (var item in source.Element(Main + listName)?.Elements(Main + itemName) ?? Enumerable.Empty<XElement>())
        {
            var copy = new XElement(item);
            // 目标工作簿没有主题部件，引用主题色的颜色去掉、退回默认色
            copy.Descendants().Where(e => e.Attribute("theme") != null).ToList().ForEach(e => e.Remove());
            list.Add(copy);
        }
        list.SetAttributeValue("count", list.Elements().Count());
        return offset;
    }

    private static XElement Section(XElement styles, string name)
        => styles.Element(Main + name) ?? throw new InvalidOperationException($"The target workbook's styles have no '{name}' section.");

    private static void Shift(XElement element, string attributeName, int offset)
    {
        if (element.Attribute(attributeName) is { } attribute) attribute.Value = ((int)attribute + offset).ToString();
    }

    private static XDocument Load(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path) ?? throw new InvalidOperationException($"The workbook has no '{path}' part.");
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    private static void Save(ZipArchive zip, string path, XDocument document)
    {
        zip.GetEntry(path)?.Delete();
        using var stream = zip.CreateEntry(path).Open();
        document.Save(stream, SaveOptions.DisableFormatting);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using JcStack.Attendance.Punch;

namespace JcStack.Attendance.Import.Parsing;

public sealed record WeComCellStyle(WeComCellTone? Tone, string? Link);

/// <summary>读单元格的颜色与超链接。MiniExcel 只给文本，而企微把异常写在样式上：
/// 个别打卡地点、设备标红，看文字推不出来，所以直接读 xlsx 的 XML。</summary>
internal static class WeComCellStyleReader
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const int ColorDominance = 40;
    private const int GreyTolerance = 16;

    /// <summary>键是 Excel 行号（从 1 起）与列字母；没有颜色也没有外部链接的单元格不在里面。</summary>
    public static Dictionary<(int Row, string Column), WeComCellStyle> Read(Stream stream, string sheetName)
    {
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var path = SheetPath(zip, sheetName);
        var result = new Dictionary<(int, string), WeComCellStyle>();
        if (path == null) return result;

        var tones = ReadTones(zip);
        var links = ReadLinks(zip, path);
        var linkIds = new Dictionary<string, string>();
        using (var reader = Open(zip, path)!)
        {
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != Main) continue;
                if (reader.LocalName == "c" && reader.GetAttribute("r") is { } cell
                    && int.TryParse(reader.GetAttribute("s"), NumberStyles.None, CultureInfo.InvariantCulture, out var style)
                    && style < tones.Count && tones[style] is { } tone)
                    result[Position(cell)] = new WeComCellStyle(tone, null);
                else if (reader.LocalName == "hyperlink" && reader.GetAttribute("ref") is { } target
                    && reader.GetAttribute("id", Relationships) is { } id && links.TryGetValue(id, out var url))
                    linkIds[target] = url;
            }
        }
        foreach (var (target, url) in linkIds)
        {
            var key = Position(target);
            result[key] = new WeComCellStyle(result.GetValueOrDefault(key)?.Tone, url);
        }
        return result;
    }

    private static (int Row, string Column) Position(string cell)
    {
        var split = cell.TakeWhile(char.IsLetter).Count();
        return (int.Parse(cell[split..], CultureInfo.InvariantCulture), cell[..split]);
    }

    private static string? SheetPath(ZipArchive zip, string sheetName)
    {
        string? id = null;
        using (var reader = Open(zip, "xl/workbook.xml"))
            while (reader != null && id == null && reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "sheet" && reader.GetAttribute("name") == sheetName)
                    id = reader.GetAttribute("id", Relationships);
        if (id == null) return null;
        using var rels = Open(zip, "xl/_rels/workbook.xml.rels");
        while (rels != null && rels.Read())
            if (rels.NodeType == XmlNodeType.Element && rels.LocalName == "Relationship" && rels.GetAttribute("Id") == id)
            {
                var target = rels.GetAttribute("Target")!;
                return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
            }
        return null;
    }

    /// <summary>只留 http(s)：「查看」那一列指向文件里的另一张表，离开文件就没有意义。</summary>
    private static Dictionary<string, string> ReadLinks(ZipArchive zip, string sheetPath)
    {
        var links = new Dictionary<string, string>();
        var folder = sheetPath[..(sheetPath.LastIndexOf('/') + 1)];
        using var reader = Open(zip, folder + "_rels/" + sheetPath[folder.Length..] + ".rels");
        while (reader != null && reader.Read())
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship" && reader.NamespaceURI == PackageRelationships
                && reader.GetAttribute("Target") is { } target
                && (target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
                links[reader.GetAttribute("Id")!] = target;
        return links;
    }

    /// <summary>按色相归类而不是比对色值：企微换一个红色不该让标红整片消失。灰字要同时有底色才算，普通正文也可能是灰的。</summary>
    private static List<WeComCellTone?> ReadTones(ZipArchive zip)
    {
        var fonts = new List<string?>();
        var fills = new List<string?>();
        var formats = new List<WeComCellTone?>();
        using var reader = Open(zip, "xl/styles.xml");
        if (reader == null) return formats;
        var section = "";
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != Main) continue;
            switch (reader.LocalName)
            {
                case "fonts" or "fills" or "cellXfs" or "cellStyleXfs" or "cellStyles" or "dxfs":
                    section = reader.LocalName;
                    break;
                case "font" when section == "fonts":
                    fonts.Add(null);
                    break;
                case "color" when section == "fonts" && fonts.Count > 0:
                    fonts[^1] = reader.GetAttribute("rgb");
                    break;
                case "fill" when section == "fills":
                    fills.Add(null);
                    break;
                case "fgColor" when section == "fills" && fills.Count > 0:
                    fills[^1] = reader.GetAttribute("rgb");
                    break;
                case "xf" when section == "cellXfs":
                    formats.Add(ToneOf(fonts.ElementAtOrDefault(Index(reader, "fontId")), fills.ElementAtOrDefault(Index(reader, "fillId"))));
                    break;
            }
        }
        return formats;
    }

    private static int Index(XmlReader reader, string attribute)
        => int.TryParse(reader.GetAttribute(attribute), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static WeComCellTone? ToneOf(string? fontRgb, string? fillRgb)
    {
        if (fontRgb is not { Length: >= 6 }) return null;
        var hex = fontRgb[^6..];
        if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return null;
        int r = rgb >> 16 & 0xFF, g = rgb >> 8 & 0xFF, b = rgb & 0xFF;
        if (r - g >= ColorDominance && r - b >= ColorDominance) return WeComCellTone.Danger;
        var grey = Math.Abs(r - g) < GreyTolerance && Math.Abs(g - b) < GreyTolerance && r > 0;
        return grey && fillRgb != null ? WeComCellTone.Muted : null;
    }

    private static XmlReader? Open(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path);
        return entry == null ? null : XmlReader.Create(entry.Open(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true });
    }
}

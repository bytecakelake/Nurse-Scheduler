using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace NurseScheduler.Tests;

/// <summary>
/// 엑셀 라이브러리와 무관하게 xlsx(OpenXML)를 직접 읽고 쓰는 테스트 도우미.
/// 엑셀 라이브러리를 교체·업그레이드해도 같은 기준으로 결과 파일을 검증하기 위해 쓴다.
/// </summary>
internal static class XlsxTestFile
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public sealed record CellStyle(string? FillArgb, bool Bold, string? FontArgb);

    public sealed record Cell(string Text, CellStyle Style);

    /// <summary>첫 번째 시트를 행 목록으로 읽는다. 빈 셀은 빈 문자열이다.</summary>
    public static List<List<Cell>> ReadFirstSheet(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var sharedStrings = Load(archive, "xl/sharedStrings.xml")?.Root?.Elements(Main + "si")
            .Select(si => string.Concat(si.Descendants(Main + "t").Select(t => t.Value)))
            .ToList() ?? [];
        var styles = ReadStyles(Load(archive, "xl/styles.xml"));
        var sheet = Load(archive, "xl/worksheets/sheet1.xml") ?? throw new InvalidDataException("sheet1.xml 없음");

        var result = new List<List<Cell>>();
        foreach (var row in sheet.Root!.Element(Main + "sheetData")!.Elements(Main + "row"))
        {
            var cells = new List<Cell>();
            foreach (var c in row.Elements(Main + "c"))
            {
                int column = ColumnIndex((string)c.Attribute("r")!);
                while (cells.Count < column)
                {
                    cells.Add(new Cell(string.Empty, new CellStyle(null, false, null)));
                }

                int styleIndex = (int?)c.Attribute("s") ?? 0;
                var style = styleIndex < styles.Count ? styles[styleIndex] : new CellStyle(null, false, null);
                cells.Add(new Cell(CellText(c, sharedStrings), style));
            }

            result.Add(cells);
        }

        return result;
    }

    /// <summary>
    /// 문자열 셀만 담은 최소 xlsx를 만든다. 사람이 엑셀에서 고친 파일처럼
    /// 내보내기와 다른 모양(열 순서, 대소문자, 빈 셀)을 가져오기 테스트에 쓰기 위함이다.
    /// </summary>
    public static void WriteSimpleSheet(string path, IReadOnlyList<IReadOnlyList<string?>> rows)
    {
        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

        Write(archive, "[Content_Types].xml", new XElement(XNamespace.Get("http://schemas.openxmlformats.org/package/2006/content-types") + "Types",
            new XElement(XNamespace.Get("http://schemas.openxmlformats.org/package/2006/content-types") + "Default",
                new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(XNamespace.Get("http://schemas.openxmlformats.org/package/2006/content-types") + "Default",
                new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(XNamespace.Get("http://schemas.openxmlformats.org/package/2006/content-types") + "Override",
                new XAttribute("PartName", "/xl/workbook.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            new XElement(XNamespace.Get("http://schemas.openxmlformats.org/package/2006/content-types") + "Override",
                new XAttribute("PartName", "/xl/worksheets/sheet1.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))));

        XNamespace pr = "http://schemas.openxmlformats.org/package/2006/relationships";
        Write(archive, "_rels/.rels", new XElement(pr + "Relationships",
            new XElement(pr + "Relationship", new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                new XAttribute("Target", "xl/workbook.xml"))));

        Write(archive, "xl/workbook.xml", new XElement(Main + "workbook",
            new XAttribute(XNamespace.Xmlns + "r", Rel),
            new XElement(Main + "sheets",
                new XElement(Main + "sheet", new XAttribute("name", "Sheet1"), new XAttribute("sheetId", "1"),
                    new XAttribute(Rel + "id", "rId1")))));

        Write(archive, "xl/_rels/workbook.xml.rels", new XElement(pr + "Relationships",
            new XElement(pr + "Relationship", new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", "worksheets/sheet1.xml"))));

        var sheetData = new XElement(Main + "sheetData");
        for (int r = 0; r < rows.Count; r++)
        {
            var row = new XElement(Main + "row", new XAttribute("r", r + 1));
            for (int c = 0; c < rows[r].Count; c++)
            {
                if (rows[r][c] is not { } text)
                {
                    continue;
                }

                row.Add(new XElement(Main + "c",
                    new XAttribute("r", ColumnName(c) + (r + 1).ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("t", "inlineStr"),
                    new XElement(Main + "is", new XElement(Main + "t", text))));
            }

            sheetData.Add(row);
        }

        Write(archive, "xl/worksheets/sheet1.xml", new XElement(Main + "worksheet", sheetData));
    }

    public static string ColumnName(int zeroBasedIndex)
    {
        string name = string.Empty;
        int n = zeroBasedIndex + 1;
        while (n > 0)
        {
            int rem = (n - 1) % 26;
            name = (char)('A' + rem) + name;
            n = (n - 1) / 26;
        }

        return name;
    }

    private static void Write(ZipArchive archive, string name, XElement root)
    {
        using var stream = archive.CreateEntry(name).Open();
        new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root).Save(stream);
    }

    private static XDocument? Load(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name);
        if (entry is null)
        {
            return null;
        }

        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    private static List<CellStyle> ReadStyles(XDocument? styles)
    {
        if (styles?.Root is not { } root)
        {
            return [];
        }

        var fonts = root.Element(Main + "fonts")?.Elements(Main + "font").ToList() ?? [];
        var fills = root.Element(Main + "fills")?.Elements(Main + "fill").ToList() ?? [];
        var result = new List<CellStyle>();
        foreach (var xf in root.Element(Main + "cellXfs")?.Elements(Main + "xf") ?? [])
        {
            int fontId = (int?)xf.Attribute("fontId") ?? 0;
            int fillId = (int?)xf.Attribute("fillId") ?? 0;
            var font = fontId < fonts.Count ? fonts[fontId] : null;
            var fill = fillId < fills.Count ? fills[fillId] : null;

            string? fillArgb = null;
            var pattern = fill?.Element(Main + "patternFill");
            if ((string?)pattern?.Attribute("patternType") == "solid")
            {
                fillArgb = (string?)pattern.Element(Main + "fgColor")?.Attribute("rgb");
            }

            bool bold = font?.Element(Main + "b") is { } b && (string?)b.Attribute("val") is null or "1" or "true";
            string? fontArgb = (string?)font?.Element(Main + "color")?.Attribute("rgb");
            result.Add(new CellStyle(fillArgb?.ToUpperInvariant(), bold, fontArgb?.ToUpperInvariant()));
        }

        return result;
    }

    private static string CellText(XElement cell, List<string> sharedStrings)
    {
        string? type = (string?)cell.Attribute("t");
        if (type == "inlineStr")
        {
            return string.Concat(cell.Descendants(Main + "t").Select(t => t.Value));
        }

        string value = cell.Element(Main + "v")?.Value ?? string.Empty;
        return type == "s" ? sharedStrings[int.Parse(value, CultureInfo.InvariantCulture)] : value;
    }

    private static int ColumnIndex(string reference)
    {
        int index = 0;
        foreach (char ch in reference)
        {
            if (!char.IsAsciiLetter(ch))
            {
                break;
            }

            index = index * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }

        return index - 1;
    }
}

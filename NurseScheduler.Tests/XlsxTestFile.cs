using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace NurseScheduler.Tests;

/// <summary>
/// 엑셀 라이브러리와 무관하게 xlsx(OpenXML)를 직접 읽고 쓰는 테스트 도우미.
/// 엑셀 라이브러리를 교체·업그레이드해도 같은 기준으로 결과 파일을 검증하기 위해 쓴다.
/// </summary>
public static class XlsxTestFile
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";

    /// <summary>셀 문자열을 파일에 담는 방식.</summary>
    public enum StringStorage
    {
        /// <summary>셀 안에 직접(<c>t="inlineStr"</c>).</summary>
        Inline,

        /// <summary>공유 문자열 표(<c>t="s"</c>). 엑셀에서 저장한 파일이 보통 이 방식이다.</summary>
        Shared,
    }

    /// <summary>셀에 적용된 채우기 색, 굵기, 글자 색(ARGB 대문자)과 테두리 정의(XML). 값이 없으면 null이다.</summary>
    public sealed record CellStyle(string? FillArgb, bool Bold, string? FontArgb, string? Border);

    public sealed record Cell(string Text, CellStyle Style);

    private static readonly CellStyle PlainStyle = new(null, false, null, null);

    /// <summary>
    /// 첫 번째 시트를 행 목록으로 읽는다. 시트 위치는 workbook.xml의 관계를 따라 찾는다.
    /// 빠진 행과 열은 빈 문자열로 채운다.
    /// </summary>
    public static List<List<string>> ReadFirstSheet(string path) =>
        ReadFirstSheetWithStyles(path).Select(row => row.Select(cell => cell.Text).ToList()).ToList();

    /// <summary>
    /// <see cref="ReadFirstSheet"/>와 같되, 각 셀의 스타일 번호를 styles.xml의
    /// cellXfs, fills, fonts까지 따라가 채우기 색과 글꼴로 풀어 함께 돌려준다.
    /// </summary>
    public static List<List<Cell>> ReadFirstSheetWithStyles(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var sharedStrings = Load(archive, "xl/sharedStrings.xml")?.Root?.Elements(Main + "si")
            .Select(si => string.Concat(si.Descendants(Main + "t").Select(t => t.Value)))
            .ToList() ?? [];
        var styles = ReadStyles(Load(archive, "xl/styles.xml"));
        var sheet = Load(archive, FirstSheetPath(archive)) ?? throw new InvalidDataException("첫 번째 시트 파일 없음");

        var result = new List<List<Cell>>();
        foreach (var row in sheet.Root!.Element(Main + "sheetData")!.Elements(Main + "row"))
        {
            // r은 1부터 시작하는 행 번호다. 없으면 바로 다음 행으로 본다.
            int rowIndex = (int?)row.Attribute("r") - 1 ?? result.Count;
            while (result.Count < rowIndex)
            {
                result.Add([]);
            }

            var cells = new List<Cell>();
            foreach (var c in row.Elements(Main + "c"))
            {
                int column = (string?)c.Attribute("r") is { } reference ? ColumnIndex(reference) : cells.Count;
                while (cells.Count < column)
                {
                    cells.Add(new Cell(string.Empty, PlainStyle));
                }

                var style = (int?)c.Attribute("s") is { } styleIndex
                    ? styles.ElementAtOrDefault(styleIndex) ?? throw new InvalidDataException($"셀 {c.Attribute("r")}의 스타일 번호 {styleIndex}가 cellXfs 범위({styles.Count}개)를 벗어남")
                    : PlainStyle;
                cells.Add(new Cell(CellText(c, sharedStrings), style));
            }

            result.Add(cells);
        }

        return result;
    }

    /// <summary>
    /// 문자열 셀만 담은 최소 xlsx를 만든다. 사람이 엑셀에서 고친 파일처럼
    /// 내보내기와 다른 모양(열 순서, 대소문자, 빈 셀, 공유 문자열)을 가져오기 테스트에 쓰기 위함이다.
    /// </summary>
    public static void WriteSimpleSheet(
        string path, IReadOnlyList<IReadOnlyList<string?>> rows, StringStorage storage = StringStorage.Inline)
    {
        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

        var shared = new List<string>();
        int sharedReferences = 0;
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

                var cell = new XElement(Main + "c",
                    new XAttribute("r", ColumnName(c) + (r + 1).ToString(CultureInfo.InvariantCulture)));
                if (storage == StringStorage.Shared)
                {
                    int index = shared.IndexOf(text);
                    if (index < 0)
                    {
                        index = shared.Count;
                        shared.Add(text);
                    }

                    sharedReferences++;
                    cell.Add(new XAttribute("t", "s"), new XElement(Main + "v", index));
                }
                else
                {
                    cell.Add(new XAttribute("t", "inlineStr"), new XElement(Main + "is", new XElement(Main + "t", text)));
                }

                row.Add(cell);
            }

            sheetData.Add(row);
        }

        var types = new XElement(ContentTypes + "Types",
            new XElement(ContentTypes + "Default",
                new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ContentTypes + "Default",
                new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(ContentTypes + "Override",
                new XAttribute("PartName", "/xl/workbook.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            new XElement(ContentTypes + "Override",
                new XAttribute("PartName", "/xl/worksheets/sheet1.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
        var workbookRels = new XElement(PackageRel + "Relationships",
            new XElement(PackageRel + "Relationship", new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", "worksheets/sheet1.xml")));

        if (storage == StringStorage.Shared)
        {
            types.Add(new XElement(ContentTypes + "Override",
                new XAttribute("PartName", "/xl/sharedStrings.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml")));
            workbookRels.Add(new XElement(PackageRel + "Relationship", new XAttribute("Id", "rId2"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings"),
                new XAttribute("Target", "sharedStrings.xml")));
            Write(archive, "xl/sharedStrings.xml", new XElement(Main + "sst",
                new XAttribute("count", sharedReferences), new XAttribute("uniqueCount", shared.Count),
                shared.Select(s => new XElement(Main + "si", new XElement(Main + "t", s)))));
        }

        Write(archive, "[Content_Types].xml", types);
        Write(archive, "_rels/.rels", new XElement(PackageRel + "Relationships",
            new XElement(PackageRel + "Relationship", new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                new XAttribute("Target", "xl/workbook.xml"))));
        Write(archive, "xl/workbook.xml", new XElement(Main + "workbook",
            new XAttribute(XNamespace.Xmlns + "r", Rel),
            new XElement(Main + "sheets",
                new XElement(Main + "sheet", new XAttribute("name", "Sheet1"), new XAttribute("sheetId", "1"),
                    new XAttribute(Rel + "id", "rId1")))));
        Write(archive, "xl/_rels/workbook.xml.rels", workbookRels);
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

    /// <summary>workbook.xml의 첫 시트가 가리키는 관계를 따라 시트 파일 경로를 찾는다.</summary>
    private static string FirstSheetPath(ZipArchive archive)
    {
        var workbook = Load(archive, "xl/workbook.xml") ?? throw new InvalidDataException("workbook.xml 없음");
        string relationId = (string?)workbook.Root?.Element(Main + "sheets")?.Elements(Main + "sheet").FirstOrDefault()?.Attribute(Rel + "id")
                            ?? throw new InvalidDataException("workbook.xml에 시트 없음");
        var rels = Load(archive, "xl/_rels/workbook.xml.rels") ?? throw new InvalidDataException("workbook.xml.rels 없음");
        string target = (string?)rels.Root?.Elements(PackageRel + "Relationship")
                            .FirstOrDefault(r => (string?)r.Attribute("Id") == relationId)?.Attribute("Target")
                        ?? throw new InvalidDataException($"관계 {relationId} 없음");

        // Target은 xl/ 기준 상대 경로이거나 패키지 기준 절대 경로(/xl/...)다.
        return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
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

    /// <summary>
    /// styles.xml에서 count 속성이 실제 자식 요소 수와 다른 목록을 "이름: count=n, 실제=m" 형태로 돌려준다.
    /// 엑셀은 이 값이 어긋난 파일을 복구 대상으로 본다.
    /// </summary>
    public static List<string> FindStyleCountMismatches(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var root = Load(archive, "xl/styles.xml")?.Root ?? throw new InvalidDataException("styles.xml 없음");
        return root.Descendants()
            .Where(e => e.Attribute("count") is not null)
            .Select(e => (e.Name.LocalName, Count: (int)e.Attribute("count")!, Actual: e.Elements().Count()))
            .Where(x => x.Count != x.Actual)
            .Select(x => $"{x.LocalName}: count={x.Count}, 실제={x.Actual}")
            .ToList();
    }

    private static List<CellStyle> ReadStyles(XDocument? styles)
    {
        if (styles?.Root is not { } root)
        {
            return [];
        }

        var fonts = root.Element(Main + "fonts")?.Elements(Main + "font").ToList() ?? [];
        var fills = root.Element(Main + "fills")?.Elements(Main + "fill").ToList() ?? [];
        var borders = root.Element(Main + "borders")?.Elements(Main + "border").ToList() ?? [];
        var result = new List<CellStyle>();
        foreach (var xf in root.Element(Main + "cellXfs")?.Elements(Main + "xf") ?? [])
        {
            int fontId = (int?)xf.Attribute("fontId") ?? 0;
            int fillId = (int?)xf.Attribute("fillId") ?? 0;
            var font = fontId < fonts.Count ? fonts[fontId] : null;
            var fill = fillId < fills.Count ? fills[fillId] : null;
            int borderId = (int?)xf.Attribute("borderId") ?? 0;
            string? border = borderId < borders.Count ? borders[borderId].ToString(SaveOptions.DisableFormatting) : null;

            string? fillArgb = null;
            var pattern = fill?.Element(Main + "patternFill");
            if ((string?)pattern?.Attribute("patternType") == "solid")
            {
                fillArgb = (string?)pattern.Element(Main + "fgColor")?.Attribute("rgb");
            }

            bool bold = font?.Element(Main + "b") is { } b && (string?)b.Attribute("val") is null or "1" or "true";
            string? fontArgb = (string?)font?.Element(Main + "color")?.Attribute("rgb");
            result.Add(new CellStyle(fillArgb?.ToUpperInvariant(), bold, fontArgb?.ToUpperInvariant(), border));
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

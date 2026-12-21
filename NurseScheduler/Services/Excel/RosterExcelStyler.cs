using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Excel;

/// <summary>
/// 내보낸 월간 근무표(xlsx)에 근무별 색상과 일별 집계 행 강조를 입힌다.
/// 엑셀 라이브러리의 서식 API에 의존하지 않도록 저장된 파일의 OpenXML을 직접 고친다.
/// LINQ to XML과 ZipArchive만 쓰므로 NativeAOT에서도 안전하다.
/// </summary>
internal static class RosterExcelStyler
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>근무 코드별 배경색(ARGB)과 글꼴. 요구사항의 색상 규칙을 한곳에 둔다.</summary>
    internal static readonly IReadOnlyDictionary<string, CellLook> ShiftLooks = new Dictionary<string, CellLook>
    {
        [ShiftCodes.Evening] = new("FFFF9900", Bold: false, FontColor: null),
        [ShiftCodes.Night] = new("FFFFFF00", Bold: false, FontColor: null),
        [ShiftCodes.Mid] = new("FF2F5597", Bold: true, FontColor: "FFFFFFFF"),
        [ShiftCodes.Off] = new("FFD9D9D9", Bold: false, FontColor: null),
        [ShiftCodes.WantedOff] = new("FFC6E0B4", Bold: false, FontColor: null),
    };

    /// <summary>하단 일별 집계 행의 강조.</summary>
    internal static readonly CellLook SummaryLook = new("FFDDEBF7", Bold: true, FontColor: null);

    internal readonly record struct CellLook(string Fill, bool Bold, string? FontColor);

    /// <param name="filePath">스타일을 입힐 xlsx 파일.</param>
    /// <param name="dayColumnHeaders">근무 코드가 들어 있는 날짜 열의 머리글(예: "1일").</param>
    /// <param name="summaryRowCount">시트 맨 아래 일별 집계 행 수.</param>
    public static void Apply(string filePath, IReadOnlyCollection<string> dayColumnHeaders, int summaryRowCount)
    {
        using var archive = ZipFile.Open(filePath, ZipArchiveMode.Update);

        var sheetEntry = archive.GetEntry("xl/worksheets/sheet1.xml")
            ?? throw new InvalidDataException("근무표 시트(sheet1.xml)를 찾을 수 없습니다.");
        var stylesEntry = archive.GetEntry("xl/styles.xml")
            ?? throw new InvalidDataException("스타일 정의(styles.xml)를 찾을 수 없습니다.");

        var sharedStrings = ReadSharedStrings(archive);
        XDocument sheet = Load(sheetEntry);
        XDocument styles = Load(stylesEntry);

        var styleBook = new StyleBook(styles);

        var rows = sheet.Root?.Element(Main + "sheetData")?.Elements(Main + "row").ToList() ?? [];
        if (rows.Count == 0)
        {
            return;
        }

        // 머리글 행에서 날짜 열의 열 문자를 찾는다.
        var dayHeaders = new HashSet<string>(dayColumnHeaders, StringComparer.Ordinal);
        var dayColumns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cell in rows[0].Elements(Main + "c"))
        {
            if (dayHeaders.Contains(CellText(cell, sharedStrings)))
            {
                dayColumns.Add(ColumnOf(cell));
            }
        }

        int firstSummaryIndex = Math.Max(1, rows.Count - summaryRowCount);
        for (int i = 1; i < rows.Count; i++)
        {
            bool isSummary = i >= firstSummaryIndex;
            foreach (var cell in rows[i].Elements(Main + "c"))
            {
                CellLook? look = null;
                if (isSummary)
                {
                    look = SummaryLook;
                }
                else if (dayColumns.Contains(ColumnOf(cell)) &&
                         ShiftLooks.TryGetValue(CellText(cell, sharedStrings), out var shiftLook))
                {
                    look = shiftLook;
                }

                if (look is { } l)
                {
                    int baseStyle = (int?)cell.Attribute("s") ?? 0;
                    cell.SetAttributeValue("s", styleBook.GetStyle(baseStyle, l));
                }
            }
        }

        styleBook.Commit();
        Save(archive, sheetEntry, sheet);
        Save(archive, stylesEntry, styles);
    }

    private static XDocument Load(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    private static void Save(ZipArchive archive, ZipArchiveEntry entry, XDocument document)
    {
        string name = entry.FullName;
        entry.Delete();
        var replacement = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = replacement.Open();
        document.Save(stream, SaveOptions.DisableFormatting);
    }

    private static List<string> ReadSharedStrings(ZipArchive archive)
    {
        var entry = archive.GetEntry("xl/sharedStrings.xml");
        if (entry is null)
        {
            return [];
        }

        var doc = Load(entry);
        return doc.Root?.Elements(Main + "si")
            .Select(si => string.Concat(si.Descendants(Main + "t").Select(t => t.Value)))
            .ToList() ?? [];
    }

    private static string CellText(XElement cell, List<string> sharedStrings)
    {
        string? type = (string?)cell.Attribute("t");
        if (type == "inlineStr")
        {
            return string.Concat(cell.Descendants(Main + "t").Select(t => t.Value)).Trim();
        }

        string value = cell.Element(Main + "v")?.Value ?? string.Empty;
        if (type == "s" && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) &&
            index >= 0 && index < sharedStrings.Count)
        {
            return sharedStrings[index].Trim();
        }

        return value.Trim();
    }

    private static string ColumnOf(XElement cell)
    {
        string reference = (string?)cell.Attribute("r") ?? string.Empty;
        int end = 0;
        while (end < reference.Length && char.IsAsciiLetter(reference[end]))
        {
            end++;
        }

        return reference[..end];
    }

    /// <summary>
    /// styles.xml의 글꼴·채우기·셀 서식 목록에 필요한 항목을 덧붙이고 인덱스를 돌려준다.
    /// 원래 셀 서식(테두리, 숫자 형식 등)은 복제해서 유지한다.
    /// </summary>
    private sealed class StyleBook
    {
        private readonly XElement _fonts;
        private readonly XElement _fills;
        private readonly XElement _cellXfs;
        private readonly Dictionary<(int BaseStyle, CellLook Look), int> _cache = [];
        private readonly Dictionary<string, int> _fillIds = new(StringComparer.Ordinal);
        private readonly Dictionary<(int BaseFont, bool Bold, string? Color), int> _fontIds = [];

        public StyleBook(XDocument styles)
        {
            var root = styles.Root ?? throw new InvalidDataException("styles.xml이 비어 있습니다.");
            _fonts = root.Element(Main + "fonts") ?? throw new InvalidDataException("styles.xml에 fonts가 없습니다.");
            _fills = root.Element(Main + "fills") ?? throw new InvalidDataException("styles.xml에 fills가 없습니다.");
            _cellXfs = root.Element(Main + "cellXfs") ?? throw new InvalidDataException("styles.xml에 cellXfs가 없습니다.");
        }

        public int GetStyle(int baseStyle, CellLook look)
        {
            if (_cache.TryGetValue((baseStyle, look), out int cached))
            {
                return cached;
            }

            var xfs = _cellXfs.Elements(Main + "xf").ToList();
            var baseXf = baseStyle >= 0 && baseStyle < xfs.Count ? xfs[baseStyle] : xfs[0];
            var xf = new XElement(baseXf);

            int baseFont = (int?)xf.Attribute("fontId") ?? 0;
            xf.SetAttributeValue("fillId", GetFill(look.Fill));
            xf.SetAttributeValue("applyFill", "1");
            if (look.Bold || look.FontColor is not null)
            {
                xf.SetAttributeValue("fontId", GetFont(baseFont, look.Bold, look.FontColor));
                xf.SetAttributeValue("applyFont", "1");
            }

            _cellXfs.Add(xf);
            int id = xfs.Count;
            _cache[(baseStyle, look)] = id;
            return id;
        }

        public void Commit()
        {
            _fonts.SetAttributeValue("count", _fonts.Elements(Main + "font").Count());
            _fills.SetAttributeValue("count", _fills.Elements(Main + "fill").Count());
            _cellXfs.SetAttributeValue("count", _cellXfs.Elements(Main + "xf").Count());
        }

        private int GetFill(string argb)
        {
            if (_fillIds.TryGetValue(argb, out int id))
            {
                return id;
            }

            id = _fills.Elements(Main + "fill").Count();
            _fills.Add(new XElement(Main + "fill",
                new XElement(Main + "patternFill", new XAttribute("patternType", "solid"),
                    new XElement(Main + "fgColor", new XAttribute("rgb", argb)),
                    new XElement(Main + "bgColor", new XAttribute("indexed", "64")))));
            _fillIds[argb] = id;
            return id;
        }

        private int GetFont(int baseFont, bool bold, string? color)
        {
            if (_fontIds.TryGetValue((baseFont, bold, color), out int id))
            {
                return id;
            }

            var fonts = _fonts.Elements(Main + "font").ToList();
            var font = new XElement(baseFont >= 0 && baseFont < fonts.Count ? fonts[baseFont] : fonts[0]);
            font.Element(Main + "b")?.Remove();
            if (bold)
            {
                // CT_Font는 자식 순서가 정해져 있지 않지만 Excel 관례대로 b를 맨 앞에 둔다.
                font.AddFirst(new XElement(Main + "b"));
            }

            if (color is not null)
            {
                var colorElement = font.Element(Main + "color");
                if (colorElement is null)
                {
                    font.Add(new XElement(Main + "color", new XAttribute("rgb", color)));
                }
                else
                {
                    colorElement.RemoveAttributes();
                    colorElement.SetAttributeValue("rgb", color);
                }
            }

            id = fonts.Count;
            _fonts.Add(font);
            _fontIds[(baseFont, bold, color)] = id;
            return id;
        }
    }
}

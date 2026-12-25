using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Excel;
using NurseScheduler.ViewModels;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>근무 코드 색 사용자 설정: 기본색, 글자색 판단, 저장, 엑셀 반영, 화면 갱신.</summary>
public class ShiftColorTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 6;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"shift_colors_{Guid.NewGuid():N}");
    private readonly string _dbPath;
    private readonly DatabaseService _db;

    private static readonly List<StaffMemberEntity> Staff =
    [
        new() { Id = 1, Name = "김수간", Role = NurseRole.Leader, TeamId = 1 },
        new() { Id = 2, Name = "이간호", Role = NurseRole.General, TeamId = 1 },
    ];

    public ShiftColorTests()
    {
        Directory.CreateDirectory(_directory);
        _dbPath = Path.Combine(_directory, "colors.db");
        _db = new DatabaseService(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static RgbColor Rgb(string hex)
    {
        Assert.True(RgbColor.TryParse(hex, out var color));
        return color;
    }

    // 직원 1은 D·E·N·M·OFF·W를 한 번씩, 직원 2는 모두 D.
    private static Dictionary<uint, Dictionary<int, string>> Assignments() => new()
    {
        [1] = new()
        {
            [1] = ShiftCodes.Day, [2] = ShiftCodes.Evening, [3] = ShiftCodes.Night,
            [4] = ShiftCodes.Mid, [5] = ShiftCodes.Off, [6] = ShiftCodes.WantedOff,
        },
        [2] = Enumerable.Range(1, 6).ToDictionary(d => d, _ => ShiftCodes.Day),
    };

    private (List<List<XlsxTestFile.Cell>> Rows, List<string> Header) Export(ShiftPalette? palette)
    {
        string path = Path.Combine(_directory, $"{Guid.NewGuid():N}.xlsx");
        new RosterExcelService().ExportScheduleToExcel(path, Year, Month, Staff, Assignments(), palette);
        var rows = XlsxTestFile.ReadFirstSheetWithStyles(path);
        return (rows, rows[0].Select(c => c.Text).ToList());
    }

    private static XlsxTestFile.CellStyle StyleOf(List<List<XlsxTestFile.Cell>> rows, List<string> header, int staffRow, int day) =>
        rows[staffRow][header.IndexOf($"{day}일")].Style;

    // 바꾸지 않았을 때 ----------------------------------------------------------------

    [Fact]
    public void Defaults_AreTheDecidedColorsAndTextFollowsContrast()
    {
        var palette = ShiftPalette.Default;

        Assert.Equal("#4ADE80", palette.Fill(ShiftCodes.Day).Hex);
        Assert.Equal("#FF9900", palette.Fill(ShiftCodes.Evening).Hex);
        Assert.Equal("#FFFF00", palette.Fill(ShiftCodes.Night).Hex);
        Assert.Equal("#2F5597", palette.Fill(ShiftCodes.Mid).Hex);
        Assert.Equal("#ECEDF2", palette.Fill(ShiftCodes.Off).Hex);
        Assert.Equal("#FF7AA8", palette.Fill(ShiftCodes.WantedOff).Hex);
        // 글자색은 배경과 대비가 높은 쪽이다. 기본색에서는 M만 흰 글자다.
        Assert.Equal([ShiftCodes.Mid], ShiftPalette.Codes.Where(palette.PrefersLightText));
        Assert.Equal(RgbColor.White, palette.TextColor(ShiftCodes.Mid));
        Assert.All(ShiftPalette.Codes.Where(code => code != ShiftCodes.Mid), code => Assert.Equal(RgbColor.DarkText, palette.TextColor(code)));
        Assert.False(palette.HasCustom);
        Assert.Empty(palette.SameColorPairs());
    }

    [Fact]
    public void Defaults_ExcelUsesTheSameColorsAndTextAsTheScreen()
    {
        var (rows, header) = Export(null);

        // 직원 1 행: 1일 D, 2일 E, 3일 N, 4일 M, 5일 OFF, 6일 W
        string[] expected = ["FF4ADE80", "FFFF9900", "FFFFFF00", "FF2F5597", "FFECEDF2", "FFFF7AA8"];
        string[] codes = [ShiftCodes.Day, ShiftCodes.Evening, ShiftCodes.Night, ShiftCodes.Mid, ShiftCodes.Off, ShiftCodes.WantedOff];
        for (int i = 0; i < codes.Length; i++)
        {
            var style = StyleOf(rows, header, 1, i + 1);
            Assert.Equal(expected[i], style.FillArgb);
            Assert.Equal(ShiftPalette.Default.Fill(codes[i]).Argb, style.FillArgb);
            Assert.Equal(ShiftPalette.Default.TextColor(codes[i]).Argb, style.FontArgb);
            Assert.Equal(codes[i] == ShiftCodes.Mid, style.Bold);
        }
    }

    [Fact]
    public void ScreenAndExcelShareDefaultsAndCustomColors()
    {
        var palette = ShiftPalette.Default.With(ShiftCodes.Off, Rgb("#336699"));
        var (rows, header) = Export(palette);

        foreach (var (code, day) in new[] { (ShiftCodes.Off, 5), (ShiftCodes.WantedOff, 6), (ShiftCodes.Day, 1) })
        {
            Assert.Equal(palette.Fill(code).Argb, StyleOf(rows, header, 1, day).FillArgb);
        }

        Assert.Equal(Rgb("#336699"), palette.Fill(ShiftCodes.Off));
        // 바꾸지 않은 W는 기본색 그대로다.
        Assert.Equal(ShiftPalette.Default.Fill(ShiftCodes.WantedOff), palette.Fill(ShiftCodes.WantedOff));
    }

    // 규칙 위반 표시(Styles/Tokens.axaml의 ErrorBrush 붉은 테두리와 안쪽 흰 고리)는 칸의 색과 상관없이 같은 모양이다.
    // 두 겹이 서로 뚜렷하게 갈리고, 어느 기본색 위에서도 둘 중 하나는 칸 색과 구분된다.
    [Fact]
    public void ViolationMarker_StaysVisibleOnEveryDefaultColor()
    {
        var border = Rgb("#B3261E");
        var ring = RgbColor.White;

        Assert.True(RgbColor.ContrastRatio(border, ring) >= 4.5);
        foreach (string code in ShiftPalette.Codes)
        {
            var fill = ShiftPalette.Default.Fill(code);
            Assert.NotEqual(border, fill);
            Assert.True(
                Math.Max(RgbColor.ContrastRatio(border, fill), RgbColor.ContrastRatio(ring, fill)) >= 2.4,
                $"{code} {fill.Hex} 위에서 위반 표시가 구분되지 않습니다.");
        }
    }

    // 글자색과 표시 ----------------------------------------------------------------

    [Theory]
    [InlineData("#000000", true)]
    [InlineData("#2F5597", true)]
    [InlineData("#8E24AA", true)]
    [InlineData("#767676", true)]
    [InlineData("#808080", false)]
    [InlineData("#FFFFFF", false)]
    [InlineData("#FFFF00", false)]
    [InlineData("#FF9900", false)]
    [InlineData("#D9D9D9", false)]
    public void TextColor_IsWhateverHasMoreContrast(string hex, bool expectLight)
    {
        var color = Rgb(hex);

        Assert.Equal(expectLight, color.PrefersLightText);
        double chosen = RgbColor.ContrastRatio(color, expectLight ? RgbColor.White : RgbColor.DarkText);
        double other = RgbColor.ContrastRatio(color, expectLight ? RgbColor.DarkText : RgbColor.White);
        Assert.True(chosen > other);
    }

    [Theory]
    [InlineData("#ff9900", "#FF9900")]
    [InlineData("FF9900", "#FF9900")]
    [InlineData("  #0a0B0c ", "#0A0B0C")]
    public void TryParse_AcceptsSixHexDigits(string text, string hex)
    {
        Assert.True(RgbColor.TryParse(text, out var color));
        Assert.Equal(hex, color.Hex);
        Assert.Equal("FF" + hex[1..], color.Argb);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#FFF")]
    [InlineData("#FF99000")]
    [InlineData("#GG9900")]
    [InlineData("red")]
    [InlineData("##FF9900")]
    [InlineData("0xFF9900")]
    public void TryParse_RejectsEverythingElse(string? text) => Assert.False(RgbColor.TryParse(text, out _));

    // 같은 색 ----------------------------------------------------------------

    [Fact]
    public void SameColorPairs_ReportsCodesWithTheSameColor()
    {
        var onScreen = ShiftPalette.Default.With(ShiftCodes.Day, Rgb("#ECEDF2"));
        Assert.Equal([(ShiftCodes.Day, ShiftCodes.Off)], onScreen.SameColorPairs());

        // 바꾼 색끼리 같아져도 알린다.
        var customs = ShiftPalette.Default.With(ShiftCodes.Day, Rgb("#112233")).With(ShiftCodes.Evening, Rgb("#112233"));
        Assert.Equal([(ShiftCodes.Day, ShiftCodes.Evening)], customs.SameColorPairs());
    }

    [Fact]
    public void SameColor_IsWarnedButNeverBlocked()
    {
        var vm = new ShiftColorsViewModel(_db);

        vm.Rows[0].ChooseSwatchCommand.Execute("#FF9900"); // D를 E의 기본색으로

        Assert.True(vm.HasSameColorWarning);
        Assert.Contains("D·E", vm.SameColorWarning);
        Assert.Equal(Rgb("#FF9900"), vm.Palette.Fill(ShiftCodes.Day));
        Assert.Equal("#FF9900", _db.GetShiftColors()[ShiftCodes.Day]);

        vm.Rows[0].ResetCommand.Execute(null);
        Assert.False(vm.HasSameColorWarning);
    }

    // 엑셀 ----------------------------------------------------------------

    [Fact]
    public void Export_WritesCustomColorToFillAndFont()
    {
        var palette = ShiftPalette.Default
            .With(ShiftCodes.Day, Rgb("#112233"))      // 어두운 색: 흰 글자
            .With(ShiftCodes.Mid, Rgb("#FFEE88"))      // 밝은 색: 어두운 글자, 굵게 유지
            .With(ShiftCodes.WantedOff, Rgb("#8E24AA"));

        var (rows, header) = Export(palette);

        var day = StyleOf(rows, header, 1, 1);
        Assert.Equal("FF112233", day.FillArgb);
        Assert.Equal("FFFFFFFF", day.FontArgb);
        var mid = StyleOf(rows, header, 1, 4);
        Assert.Equal("FFFFEE88", mid.FillArgb);
        Assert.True(mid.Bold);
        Assert.Equal("FF1B1C22", mid.FontArgb);
        Assert.Equal("FF8E24AA", StyleOf(rows, header, 1, 6).FillArgb);
        Assert.Equal("FFFFFFFF", StyleOf(rows, header, 1, 6).FontArgb);
        // 직원 2행의 D도 같은 색이다.
        Assert.Equal("FF112233", StyleOf(rows, header, 2, 3).FillArgb);
        // 바꾸지 않은 E는 기본색 그대로다.
        Assert.Equal("FFFF9900", StyleOf(rows, header, 1, 2).FillArgb);
        Assert.Empty(XlsxTestFile.FindStyleCountMismatches(Path.Combine(_directory, Directory.GetFiles(_directory, "*.xlsx").Single())));
    }

    [Fact]
    public async Task ExportFromViewModel_UsesTheCurrentPalette()
    {
        var vm = new RosterViewModel(_db) { SelectedYear = Year, SelectedMonth = 5, RandomSeed = 42 };
        await TestRosters.GenerateAsync(vm);
        vm.Colors.Rows.First(r => r.Code == ShiftCodes.Night).ChooseSwatchCommand.Execute("#1E88E5");
        string path = Path.Combine(_directory, "vm.xlsx");

        vm.ExportScheduleToExcel(path);

        var rows = XlsxTestFile.ReadFirstSheetWithStyles(path);
        var nights = rows.Skip(1).Take(vm.RosterRows.Count).SelectMany(r => r).Where(c => c.Text == ShiftCodes.Night).ToList();
        Assert.NotEmpty(nights);
        Assert.All(nights, c => Assert.Equal("FF1E88E5", c.Style.FillArgb));
    }

    // 저장 ----------------------------------------------------------------

    [Fact]
    public void Persistence_SurvivesANewDatabaseServiceAndStoresOnlyCustomizedCodes()
    {
        var vm = new ShiftColorsViewModel(_db);
        Assert.Empty(_db.GetShiftColors());

        TypeHex(vm.Rows.First(r => r.Code == ShiftCodes.Evening), "#123abc");
        vm.Rows.First(r => r.Code == ShiftCodes.Off).ChooseSwatchCommand.Execute("#43A047");
        _db.Dispose();

        using var reopened = new DatabaseService(_dbPath);
        var stored = reopened.GetShiftColors();
        Assert.Equal(2, stored.Count);
        Assert.Equal("#123ABC", stored[ShiftCodes.Evening]);

        var next = new ShiftColorsViewModel(reopened);
        Assert.Equal(Rgb("#123ABC"), next.Palette.Fill(ShiftCodes.Evening));
        Assert.Equal(Rgb("#43A047"), next.Palette.Fill(ShiftCodes.Off));
        Assert.True(next.Rows.First(r => r.Code == ShiftCodes.Evening).IsCustom);
        Assert.False(next.Rows.First(r => r.Code == ShiftCodes.Night).IsCustom);
    }

    [Fact]
    public void ScreenBrushes_FollowThePaletteOfTheUser()
    {
        var vm = new ShiftColorsViewModel(_db);
        var defaults = NurseScheduler.Views.ShiftBrushes.Create(vm.Palette).ToDictionary(item => item.Key, item => item.Brush.Color);
        Assert.Equal(Avalonia.Media.Color.FromRgb(0x4A, 0xDE, 0x80), defaults["ShiftDayBrush"]);

        _db.SetShiftColor(ShiftCodes.Evening, Rgb("#123ABC"));
        _db.SetShiftColor(ShiftCodes.WantedOff, Rgb("#43A047"));
        var changed = new ShiftColorsViewModel(_db);
        var brushes = NurseScheduler.Views.ShiftBrushes.Create(changed.Palette).ToDictionary(item => item.Key, item => item.Brush.Color);

        Assert.Equal(6, brushes.Count);
        Assert.Equal(Avalonia.Media.Color.FromRgb(0x12, 0x3A, 0xBC), brushes["ShiftEveningBrush"]);
        Assert.Equal(Avalonia.Media.Color.FromRgb(0x43, 0xA0, 0x47), brushes["ShiftWantedOffBrush"]);
        Assert.Equal(defaults["ShiftDayBrush"], brushes["ShiftDayBrush"]);
        Assert.Equal(defaults["ShiftMidBrush"], brushes["ShiftMidBrush"]);
    }

    [Fact]
    public void StoredColorsEqualToTheOldDefaults_KeepApplyingToScreenAndExcelUntilReset()
    {
        // 이전 버전에서 사용자가 D와 W를 예전 기본색과 같은 값으로 저장해 둔 경우도 사용자가 정한 색이다.
        _db.SetShiftColor(ShiftCodes.Day, Rgb("#E6F4EA"));
        _db.SetShiftColor(ShiftCodes.WantedOff, Rgb("#FFCDD2"));
        _db.Dispose();
        using var reopened = new DatabaseService(_dbPath);

        var vm = new ShiftColorsViewModel(reopened);

        Assert.Equal(Rgb("#E6F4EA"), vm.Palette.Fill(ShiftCodes.Day));
        Assert.Equal(Rgb("#FFCDD2"), vm.Palette.Fill(ShiftCodes.WantedOff));
        Assert.Equal(Rgb("#FF9900"), vm.Palette.Fill(ShiftCodes.Evening));
        Assert.Equal(["#E6F4EA", "#FFCDD2"], reopened.GetShiftColors().OrderBy(pair => pair.Key).Select(pair => pair.Value).Order());
        var (rows, header) = Export(vm.Palette);
        Assert.Equal("FFE6F4EA", StyleOf(rows, header, 1, 1).FillArgb);
        Assert.Equal("FFFFCDD2", StyleOf(rows, header, 1, 6).FillArgb);
        Assert.Equal("FFFF9900", StyleOf(rows, header, 1, 2).FillArgb);

        // 코드별 초기화와 모두 초기화는 새 기본색으로 돌아간다.
        vm.Rows.First(r => r.Code == ShiftCodes.Day).ResetCommand.Execute(null);
        Assert.Equal(Rgb("#4ADE80"), vm.Palette.Fill(ShiftCodes.Day));
        Assert.Equal(Rgb("#FFCDD2"), vm.Palette.Fill(ShiftCodes.WantedOff));
        vm.ResetAllCommand.Execute(null);
        Assert.Equal(Rgb("#FF7AA8"), vm.Palette.Fill(ShiftCodes.WantedOff));
        Assert.Empty(reopened.GetShiftColors());
    }

    [Fact]
    public void OlderDatabaseWithoutTheColorTable_OpensWithoutLosingData()
    {
        string path = Path.Combine(_directory, "older.db");
        using (var old = new DatabaseService(path))
        {
            old.SetWantedOff(1, Year, Month, 3);
            old.ReplaceSavedSchedule(Year, Month, new() { [1] = new() { [1] = ShiftCodes.Day } });
        }

        using (var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(path).Build()))
        {
            raw.OpenConnection();
            raw.Execute("DROP TABLE ShiftColorEntity");
        }

        using var upgraded = new DatabaseService(path);

        Assert.Empty(upgraded.GetShiftColors());
        Assert.NotEmpty(upgraded.GetAllStaff());
        Assert.Single(upgraded.GetWantedOffs(Year, Month));
        Assert.Single(upgraded.GetSavedSchedule(Year, Month));
        upgraded.SetShiftColor(ShiftCodes.Mid, Rgb("#112233"));
        Assert.Equal("#112233", upgraded.GetShiftColors()[ShiftCodes.Mid]);
    }

    [Fact]
    public void InvalidStoredValues_FallBackToDefaultsWithoutCrashing()
    {
        _db.Dispose();
        using (var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_dbPath).Build()))
        {
            raw.OpenConnection();
            raw.Execute("INSERT INTO ShiftColorEntity (Code, Color) VALUES ('E', 'not-a-color')");
            raw.Execute("INSERT INTO ShiftColorEntity (Code, Color) VALUES ('N', '')");
            raw.Execute("INSERT INTO ShiftColorEntity (Code, Color) VALUES ('X', '#112233')");
            raw.Execute("INSERT INTO ShiftColorEntity (Code, Color) VALUES ('M', '#112233')");
        }

        using var reopened = new DatabaseService(_dbPath);
        var vm = new ShiftColorsViewModel(reopened);

        Assert.Equal(ShiftPalette.Default.Fill(ShiftCodes.Evening), vm.Palette.Fill(ShiftCodes.Evening));
        Assert.Equal(ShiftPalette.Default.Fill(ShiftCodes.Night), vm.Palette.Fill(ShiftCodes.Night));
        Assert.False(vm.Rows.First(r => r.Code == ShiftCodes.Evening).IsCustom);
        Assert.Equal(Rgb("#112233"), vm.Palette.Fill(ShiftCodes.Mid));
        Assert.False(vm.Palette.IsCustom("X"));
    }

    [Fact]
    public void InvalidHexInput_IsRejectedAndKeepsTheCurrentColor()
    {
        var vm = new ShiftColorsViewModel(_db);
        var row = vm.Rows.First(r => r.Code == ShiftCodes.Night);

        TypeHex(row, "#12");

        Assert.StartsWith("N: '#12'", vm.HexError);
        Assert.Equal(ShiftPalette.Default.Fill(ShiftCodes.Night).Hex, row.HexInput);
        Assert.False(row.IsCustom);
        Assert.Empty(_db.GetShiftColors());
        Assert.Equal(ShiftPalette.Default.Fill(ShiftCodes.Night), vm.Palette.Fill(ShiftCodes.Night));

        TypeHex(row, "#abcdef");
        Assert.Empty(vm.HexError);
        Assert.Equal("#ABCDEF", row.HexInput);
        Assert.True(row.IsCustom);
    }

    /// <summary>입력칸에 쓰고 마친다(포커스를 잃거나 Enter).</summary>
    private static void TypeHex(ShiftColorRowViewModel row, string text)
    {
        row.HexInput = text;
        row.CommitHexInput();
    }

    [Fact]
    public void HexInput_IsNotAppliedOrCheckedUntilCommitted()
    {
        var vm = new ShiftColorsViewModel(_db);
        var row = vm.Rows.First(r => r.Code == ShiftCodes.Night);

        foreach (string text in new[] { "#", "#1", "#123456" })
        {
            row.HexInput = text;
            Assert.Empty(vm.HexError);
            Assert.False(vm.Palette.IsCustom(ShiftCodes.Night));
        }

        row.CommitHexInput();
        Assert.Equal(Rgb("#123456"), vm.Palette.Fill(ShiftCodes.Night));
    }

    [Fact]
    public void HexError_GoesAwayWhenItNoLongerApplies()
    {
        var main = new MainViewModel(() => { }, _db);
        var vm = main.ColorsVm;
        var row = vm.Rows.First(r => r.Code == ShiftCodes.Night);

        // 다시 입력하기 시작한 경우
        TypeHex(row, "x");
        Assert.Equal(ShiftCodes.Night, vm.HexErrorCode);
        row.HexInput = "#1";
        Assert.Empty(vm.HexError);
        Assert.Empty(vm.HexErrorCode);

        // 그 행의 색을 견본이나 되돌리기로 바꾼 경우
        TypeHex(row, "x");
        row.ChooseSwatchCommand.Execute("#123456");
        Assert.Empty(vm.HexError);
        TypeHex(row, "x");
        row.ResetCommand.Execute(null);
        Assert.Empty(vm.HexError);

        // 모두 기본색으로 되돌린 경우
        TypeHex(row, "x");
        vm.ResetAllCommand.Execute(null);
        Assert.Empty(vm.HexError);

        // 다른 탭에 다녀온 경우
        TypeHex(row, "x");
        main.SwitchToRosterTabCommand.Execute(null);
        main.SwitchToColorsTabCommand.Execute(null);
        Assert.Empty(vm.HexError);
        Assert.Empty(vm.HexErrorCode);
    }

    [Fact]
    public void HexError_StaysWhenAnotherRowChangesOrIsLeft()
    {
        var vm = new ShiftColorsViewModel(_db);
        var night = vm.Rows.First(r => r.Code == ShiftCodes.Night);
        var evening = vm.Rows.First(r => r.Code == ShiftCodes.Evening);
        TypeHex(night, "x");
        string error = vm.HexError;
        Assert.StartsWith("N: 'x'", error);

        // 오류가 난 칸에서 Tab으로 나가며 다시 한 번 반영되는 경우
        night.CommitHexInput();
        Assert.Equal(error, vm.HexError);

        // 다른 행의 견본이나 되돌리기를 누른 경우
        evening.ChooseSwatchCommand.Execute("#123456");
        Assert.Equal(error, vm.HexError);
        Assert.Equal(ShiftCodes.Night, vm.HexErrorCode);
        evening.ResetCommand.Execute(null);
        Assert.Equal(error, vm.HexError);

        // 다른 행을 거쳐 지나가는 경우: 바꾸지 않고 나가거나 그 행에서 입력을 시작해도 N의 오류는 그대로다.
        evening.CommitHexInput();
        evening.HexInput = "#abcdef";
        evening.CommitHexInput();
        Assert.Equal(error, vm.HexError);
        Assert.Equal(ShiftCodes.Night, vm.HexErrorCode);

        // 다른 행의 입력이 잘못되면 가장 최근 오류로 바뀌고, 그 오류도 그 행이 정한다.
        TypeHex(evening, "빨강");
        Assert.StartsWith("E: '빨강'", vm.HexError);
        Assert.Equal(ShiftCodes.Evening, vm.HexErrorCode);
        night.ChooseSwatchCommand.Execute("#654321");
        Assert.StartsWith("E: '빨강'", vm.HexError);

        // 오류가 난 행을 바꾸면 지워진다.
        evening.ChooseSwatchCommand.Execute("#123456");
        Assert.Empty(vm.HexError);
        Assert.Empty(vm.HexErrorCode);
    }

    [Fact]
    public void HexInput_SameColorInOtherCase_IsNotSavedAsCustom()
    {
        var vm = new ShiftColorsViewModel(_db);
        var row = vm.Rows.First(r => r.Code == ShiftCodes.WantedOff);

        TypeHex(row, "#ff7aa8");

        Assert.Equal("#FF7AA8", row.HexInput);
        Assert.False(row.IsCustom);
        Assert.Empty(_db.GetShiftColors());
    }

    [Fact]
    public void InvalidHexInputAfterACustomColor_RestoresThatColor()
    {
        var vm = new ShiftColorsViewModel(_db);
        var row = vm.Rows.First(r => r.Code == ShiftCodes.Night);
        TypeHex(row, "#123456");

        TypeHex(row, "빨강");

        Assert.StartsWith("N: '빨강'", vm.HexError);
        Assert.Equal("#123456", row.HexInput);
        Assert.Equal(Rgb("#123456"), vm.Palette.Fill(ShiftCodes.Night));
    }

    // 색 견본 ----------------------------------------------------------------

    [Fact]
    public void Swatches_AreNamedWithTheCodeAColorNameAndHex_AndMarkTheCurrentColor()
    {
        var vm = new ShiftColorsViewModel(_db);
        var row = vm.Rows.First(r => r.Code == ShiftCodes.Evening);

        var blue = row.Swatches.First(s => s.Hex == "#1E88E5");
        Assert.Equal("E 파랑 #1E88E5", blue.AutomationName);
        Assert.Equal(ShiftPalette.Swatches.Count, row.Swatches.Select(s => s.AutomationName).Distinct().Count());
        Assert.DoesNotContain(row.Swatches, s => s.IsSelected);

        row.ChooseSwatchCommand.Execute(blue.Hex);

        Assert.Equal([blue], row.Swatches.Where(s => s.IsSelected));
        Assert.Equal("E 파랑 #1E88E5, 현재 색", blue.AutomationName);
        Assert.DoesNotContain(vm.Rows.First(r => r.Code == ShiftCodes.Night).Swatches, s => s.IsSelected);

        row.ResetCommand.Execute(null);

        Assert.DoesNotContain(row.Swatches, s => s.IsSelected);
    }

    [Fact]
    public void Swatches_MarkTheDefaultColorWhenItEqualsOne()
    {
        var vm = new ShiftColorsViewModel(_db);

        // OFF의 화면 기본색은 견본에 없고, 직접 입력한 색이 견본과 같으면 그 견본이 현재 색이다.
        var row = vm.Rows.First(r => r.Code == ShiftCodes.Off);
        TypeHex(row, "#d9d9d9");

        Assert.Equal("#D9D9D9", Assert.Single(row.Swatches, s => s.IsSelected).Hex);
    }

    // 초기화 ----------------------------------------------------------------

    [Fact]
    public void Reset_ReturnsOneCodeOrAllCodesToTheirDefaults()
    {
        var vm = new ShiftColorsViewModel(_db);
        vm.Rows[1].ChooseSwatchCommand.Execute("#43A047");
        vm.Rows[2].ChooseSwatchCommand.Execute("#1E88E5");
        vm.Rows[3].ChooseSwatchCommand.Execute("#8E24AA");

        vm.Rows[1].ResetCommand.Execute(null);

        Assert.Equal([ShiftCodes.Night, ShiftCodes.Mid], _db.GetShiftColors().Keys.OrderBy(code => ShiftPalette.Codes.ToList().IndexOf(code)));
        Assert.Equal(ShiftPalette.Default.Fill(ShiftCodes.Evening), vm.Palette.Fill(ShiftCodes.Evening));
        Assert.Equal(ShiftPalette.Default.Fill(ShiftCodes.Evening), vm.Palette.Fill(ShiftCodes.Evening));
        Assert.True(vm.HasCustomColor);

        vm.ResetAllCommand.Execute(null);

        Assert.Empty(_db.GetShiftColors());
        Assert.False(vm.HasCustomColor);
        Assert.All(vm.Rows, row => Assert.False(row.IsCustom));
        Assert.Equal(ShiftPalette.Default.Fill(ShiftCodes.Mid), vm.Palette.Fill(ShiftCodes.Mid));
        Assert.Equal(ShiftPalette.Default.Fill(ShiftCodes.Mid).Hex, vm.Rows[3].HexInput);
    }

    [Fact]
    public void ResetOnAFreshDatabase_DoesNothing()
    {
        var vm = new ShiftColorsViewModel(_db);

        vm.ResetAllCommand.Execute(null);
        vm.Rows[0].ResetCommand.Execute(null);

        Assert.Empty(_db.GetShiftColors());
        Assert.False(vm.HasCustomColor);
    }

    // 화면 ----------------------------------------------------------------

    [Fact]
    public async Task ChangingAColor_RestylesTheRealRosterCells()
    {
        var vm = new RosterViewModel(_db) { SelectedYear = Year, SelectedMonth = 5, RandomSeed = 42 };
        await TestRosters.GenerateAsync(vm);
        var cells = vm.RosterRows.SelectMany(row => row.Cells).ToList();
        var evening = cells.Where(c => c.ShiftCode == ShiftCodes.Evening).ToList();
        var others = cells.Except(evening).ToList();
        Assert.NotEmpty(evening);
        Assert.All(evening, c => Assert.False(c.UsesLightText));

        var changed = new HashSet<RosterCellViewModel>();
        foreach (var cell in cells)
        {
            cell.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(RosterCellViewModel.UsesLightText))
                {
                    changed.Add(cell);
                }
            };
        }

        // 설정 화면의 뷰모델만 거친다. 칸에는 직접 손대지 않는다.
        vm.Colors.Rows.First(r => r.Code == ShiftCodes.Evening).ChooseSwatchCommand.Execute("#3949AB");

        Assert.All(evening, c => Assert.True(c.UsesLightText));
        Assert.All(evening, c => Assert.Contains(c, changed));
        Assert.All(others.Where(c => c.ShiftCode is ShiftCodes.Day or ShiftCodes.Night), c => Assert.False(c.UsesLightText));
    }

    [Fact]
    public async Task VisitingColorsTab_ShowsTheSameSavedRosterAndStaffTabChangesAreApplied()
    {
        var main = new MainViewModel(() => { }, _db);
        var roster = main.RosterVm;
        roster.SelectedYear = Year;
        roster.SelectedMonth = 5;
        await TestRosters.GenerateAsync(roster);
        var shown = roster.RosterRows.SelectMany(r => r.Cells).Select(c => (c.StaffId, c.Day, c.ShiftCode)).ToList();
        Assert.NotEmpty(shown);

        main.SwitchToColorsTabCommand.Execute(null);
        TypeHex(main.ColorsVm.Rows.First(r => r.Code == ShiftCodes.Night), "#101010");
        main.SwitchToRosterTabCommand.Execute(null);

        Assert.True(main.IsRosterTab);
        Assert.True(roster.HasRoster);
        Assert.Equal(shown, roster.RosterRows.SelectMany(r => r.Cells).Select(c => (c.StaffId, c.Day, c.ShiftCode)).ToList());

        // 직원 탭에서 바꾼 내용은 색상 탭을 거쳐 돌아와도 반영한다.
        main.SwitchToStaffTabCommand.Execute(null);
        uint deleted = roster.StaffList[^1].Id;
        _db.RemoveStaff(deleted);
        main.SwitchToColorsTabCommand.Execute(null);
        main.SwitchToRosterTabCommand.Execute(null);

        Assert.DoesNotContain(roster.StaffList, s => s.Id == deleted);
    }

    [Fact]
    public async Task ColorChange_KeepsTheShownRosterAndTheSavedRoster()
    {
        var vm = new RosterViewModel(_db) { SelectedYear = Year, SelectedMonth = 5, RandomSeed = 42 };
        await TestRosters.GenerateAsync(vm);
        Assert.True(vm.HasRoster);

        var rows = vm.RosterRows;
        var codes = rows.SelectMany(r => r.Cells).Select(c => (c.StaffId, c.Day, c.ShiftCode, c.HasWarning)).ToList();
        string status = vm.StatusMessage;
        var warnings = vm.ValidationWarnings.Select(w => w.Message).ToList();
        var saved = _db.GetSavedSchedule(Year, 5).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).ToList();

        int notifications = 0;
        vm.Colors.PaletteChanged += () => notifications++;
        vm.Colors.Rows.First(r => r.Code == ShiftCodes.Mid).ChooseSwatchCommand.Execute("#FDD835");
        TypeHex(vm.Colors.Rows.First(r => r.Code == ShiftCodes.Day), "#101010");
        vm.Colors.Rows.First(r => r.Code == ShiftCodes.Day).ResetCommand.Execute(null);
        vm.Colors.ResetAllCommand.Execute(null);

        Assert.Equal(4, notifications);
        Assert.Same(rows, vm.RosterRows);
        Assert.Equal(codes, vm.RosterRows.SelectMany(r => r.Cells).Select(c => (c.StaffId, c.Day, c.ShiftCode, c.HasWarning)).ToList());
        Assert.True(vm.HasRoster);
        Assert.Equal(status, vm.StatusMessage);
        Assert.Equal(warnings, vm.ValidationWarnings.Select(w => w.Message).ToList());
        Assert.Equal(saved, _db.GetSavedSchedule(Year, 5).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).ToList());
    }
}

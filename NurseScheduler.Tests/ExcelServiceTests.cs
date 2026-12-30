using NurseScheduler.Models;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Excel;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 월간 근무표 엑셀 입출력 검증. 결과 파일은 <see cref="XlsxTestFile"/>로 직접 읽어
/// 엑셀 라이브러리(MiniExcel) 버전과 무관하게 같은 기준으로 확인한다.
/// </summary>
public class ExcelServiceTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 6; // 30일
    private const int Days = 30;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"roster_excel_{Guid.NewGuid():N}");
    private readonly RosterExcelService _service = new();

    private static readonly List<StaffMemberEntity> Staff =
    [
        new() { TenureMonths = 24, Id = 1, Name = "김수간", Role = NurseRole.Leader, TeamId = 1, TeamDisplayName = "1팀" },
        new() { TenureMonths = 24, Id = 2, Name = "이간호", Role = NurseRole.General, TeamId = 1, TeamDisplayName = "1팀" },
        new() { TenureMonths = 24, Id = 3, Name = "박신입", Role = NurseRole.Newbie, TeamId = 2, TeamDisplayName = "2팀" },
    ];

    public ExcelServiceTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private string NewPath() => Path.Combine(_directory, $"{Guid.NewGuid():N}.xlsx");

    private static Dictionary<uint, Dictionary<int, string>> SampleAssignments() => new()
    {
        [1] = new() { [1] = ShiftCodes.Day, [2] = ShiftCodes.Night, [3] = ShiftCodes.Off, [4] = ShiftCodes.Mid },
        [2] = new() { [1] = ShiftCodes.Evening, [2] = ShiftCodes.Day, [3] = ShiftCodes.Night, [4] = ShiftCodes.WantedOff },
        // 3번 직원은 일부 날짜만 지정한다. 나머지는 OFF로 내보내야 한다.
        [3] = new() { [1] = ShiftCodes.Night, [5] = ShiftCodes.Evening },
    };

    private List<List<string>> ExportSample()
    {
        string path = NewPath();
        _service.ExportScheduleToExcel(path, Year, Month, Staff, SampleAssignments());
        return XlsxTestFile.ReadFirstSheet(path);
    }

    [Fact]
    public void ExportAndImportMonthlySchedule_RoundTripsAccurately()
    {
        string path = NewPath();
        var assignments = SampleAssignments();

        _service.ExportScheduleToExcel(path, Year, Month, Staff, assignments);
        var imported = _service.ImportScheduleFromExcel(path, Year, Month, Staff).Assignments;

        Assert.Equal(new uint[] { 1, 2, 3 }, imported.Keys.Order());
        foreach (var staff in Staff)
        {
            for (int day = 1; day <= Days; day++)
            {
                string expected = assignments[staff.Id].GetValueOrDefault(day, ShiftCodes.Off);
                Assert.Equal(expected, imported[staff.Id][day]);
            }
        }
    }

    [Fact]
    public void Import_MatchesExportedNumericIdsWhenNamesChanged()
    {
        // 내보낸 ID는 숫자 셀이다. 이름을 모두 바꾼 직원 목록으로 가져와도 ID로 찾아야 한다.
        string path = NewPath();
        var assignments = SampleAssignments();
        _service.ExportScheduleToExcel(path, Year, Month, Staff, assignments);
        var renamed = Staff.Select(s => new StaffMemberEntity { TenureMonths = 24, Id = s.Id, Name = s.Name + "(개명)", Role = s.Role, TeamId = s.TeamId, TeamDisplayName = s.TeamDisplayName }).ToList();

        var imported = _service.ImportScheduleFromExcel(path, Year, Month, renamed).Assignments;

        Assert.Equal(new uint[] { 1, 2, 3 }, imported.Keys.Order());
        Assert.Equal(ShiftCodes.Mid, imported[1][4]);
        Assert.Equal(ShiftCodes.WantedOff, imported[2][4]);
        Assert.Equal(ShiftCodes.Evening, imported[3][5]);
    }

    [Fact]
    public void Export_WritesHeaderInFixedOrder()
    {
        var header = ExportSample()[0].ToList();

        var expected = new List<string> { "ID", "이름", "팀", "역할" };
        expected.AddRange(Enumerable.Range(1, Days).Select(d => $"{d}일"));
        expected.AddRange(["D 합계", "E 합계", "N 합계", "M 합계", "OFF 합계", "총 근무"]);
        Assert.Equal(expected, header);
    }

    [Theory]
    [InlineData("1팀", "리더")] // 지금 버전이 쓰는 이름
    [InlineData("Team1", "Leader")] // 이전 버전이 쓴 열거형 이름
    [InlineData("", "")] // 팀과 역할 열이 비어 있거나 알 수 없어도 직원은 ID와 이름으로 맞춘다.
    public void Import_ReadsFilesWithEitherKindOfTeamAndRoleNames(string team, string role)
    {
        string path = NewPath();
        List<string?> header = ["ID", "이름", "팀", "역할", .. Enumerable.Range(1, Days).Select(d => $"{d}일")];
        List<string?> row = ["1", "김수간", team, role, ShiftCodes.Day, ShiftCodes.Night, .. Enumerable.Repeat<string?>(ShiftCodes.Off, Days - 2)];
        XlsxTestFile.WriteSimpleSheet(path, [header, row]);

        var imported = _service.ImportScheduleFromExcel(path, Year, Month, Staff);

        Assert.Equal(ShiftCodes.Day, imported.Assignments[1][1]);
        Assert.Equal(ShiftCodes.Night, imported.Assignments[1][2]);
        Assert.Empty(imported.UnmatchedRows);
        Assert.Empty(imported.ConflictRows);
    }

    private static StaffMemberEntity Member(uint id, string name, int teamId, string teamName) =>
        new() { TenureMonths = 24, Id = id, Name = name, Role = NurseRole.General, TeamId = teamId, TeamDisplayName = teamName };

    [Fact]
    public void Export_WritesTheStoredTeamNameAndImportStillReadsTheFileAfterTheTeamsAreRenamed()
    {
        string path = NewPath();
        var staff = new List<StaffMemberEntity> { Member(1, "김수간", 1, "내과"), Member(2, "이간호", 2, "소아 병동"), Member(3, "박신입", 3, "응급실") };
        _service.ExportScheduleToExcel(path, Year, Month, staff, SampleAssignments());

        var rows = XlsxTestFile.ReadFirstSheet(path);
        int teamColumn = rows[0].IndexOf("팀");
        Assert.Equal(["내과", "소아 병동", "응급실"], rows.Skip(1).Take(3).Select(row => row[teamColumn]));

        // 팀 이름을 바꾸고 팀이 하나 늘어도 가져오기는 팀 열을 읽지 않으므로 ID와 이름으로 직원을 맞춘다.
        var renamed = new List<StaffMemberEntity> { Member(1, "김수간", 1, "순환기내과"), Member(2, "이간호", 4, "새 팀"), Member(3, "박신입", 3, "119") };
        var imported = _service.ImportScheduleFromExcel(path, Year, Month, renamed);

        Assert.Empty(imported.UnmatchedRows);
        Assert.Empty(imported.ConflictRows);
        Assert.Equal(SampleAssignments()[1][4], imported.Assignments[1][4]);
        Assert.Equal(ShiftCodes.Night, imported.Assignments[3][1]);
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+1")]
    [InlineData("-1")]
    [InlineData("@SUM(1)")]
    [InlineData("=HYPERLINK(\"http://example.invalid\",\"x\")")]
    [InlineData("=cmd|' /C calc'!A0")]
    public void Export_WritesATeamNameThatLooksLikeAFormulaAsPlainText(string teamName)
    {
        string path = NewPath();
        var staff = new List<StaffMemberEntity> { Member(1, "김수간", 1, teamName), Member(2, "이간호", 2, new string('가', TeamEntity.MaxNameLength)) };

        _service.ExportScheduleToExcel(path, Year, Month, staff, SampleAssignments());

        // 글자 그대로 돌아오고, 칸은 문자열 형식이며 수식 요소가 하나도 없다.
        var rows = XlsxTestFile.ReadFirstSheet(path);
        int teamColumn = rows[0].IndexOf("팀");
        Assert.Equal(teamName, rows[1][teamColumn]);
        Assert.Equal(TeamEntity.MaxNameLength, rows[2][teamColumn].Length);
        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
        using var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        string sheet = reader.ReadToEnd();
        Assert.DoesNotContain("<x:f>", sheet);
        Assert.DoesNotContain("<x:f ", sheet);
        Assert.Matches(@"<x:c r=""C2"" t=""str""", sheet);
        Assert.Empty(XlsxTestFile.FindStyleCountMismatches(path));

        // 같은 파일을 직원 목록으로 다시 읽어도 직원을 맞춘다.
        Assert.Empty(_service.ImportScheduleFromExcel(path, Year, Month, staff).UnmatchedRows);
    }

    [Fact]
    public void Export_ListsStaffInTheOrderTheyAreGiven_SoTheTeamsComeInCreationOrderEvenAfterRenames()
    {
        string dbPath = Path.Combine(_directory, "teams.db");
        using var db = TestRosters.OpenWithStaff(dbPath);
        Assert.Null(db.AddTeam("가나다"));
        Assert.Null(db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "새직원", Role = NurseRole.General, TeamId = 3 }));
        Assert.Null(db.RenameTeam(1, "하하")); // 이름이 뒤로 가도 순서는 만든 순서다.

        string path = NewPath();
        var staff = db.GetAllStaff();
        _service.ExportScheduleToExcel(path, 2026, 5, staff, new Dictionary<uint, Dictionary<int, string>>());

        var rows = XlsxTestFile.ReadFirstSheet(path);
        int teamColumn = rows[0].IndexOf("팀");
        var teams = rows.Skip(1).Take(staff.Count).Select(row => row[teamColumn]).ToList();
        Assert.Equal(["하하", "하하", "하하", "하하", "하하", "2팀", "2팀", "2팀", "2팀", "2팀", "가나다"], teams);
    }

    [Fact]
    public void ExportedFileWithKoreanNames_ImportsBackToTheSameRoster()
    {
        string path = NewPath();
        _service.ExportScheduleToExcel(path, Year, Month, Staff, SampleAssignments());

        var imported = _service.ImportScheduleFromExcel(path, Year, Month, Staff);

        Assert.Equal(ShiftCodes.Mid, imported.Assignments[1][4]);
        Assert.Equal(ShiftCodes.Evening, imported.Assignments[3][5]);
        Assert.Empty(imported.UnmatchedRows);
    }

    [Fact]
    public void Export_WritesStaffRowsWithPerPersonTotals()
    {
        var rows = ExportSample();
        var header = rows[0].ToList();
        string Value(int row, string column) => rows[row][header.IndexOf(column)];

        // 머리글 다음에 직원이 입력 순서대로 나온다.
        Assert.Equal(["1", "2", "3"], new[] { Value(1, "ID"), Value(2, "ID"), Value(3, "ID") });
        Assert.Equal("김수간", Value(1, "이름"));
        // 팀과 역할은 화면과 같은 한국어 이름으로 쓴다.
        Assert.Equal("1팀", Value(1, "팀"));
        Assert.Equal("리더", Value(1, "역할"));
        Assert.Equal("2팀", Value(3, "팀"));
        Assert.Equal("신규", Value(3, "역할"));
        Assert.Equal("일반", Value(2, "역할"));
        Assert.DoesNotContain(rows.Skip(1).Take(3).SelectMany(row => row), cell => cell is "Team1" or "Team2" or "Leader" or "General" or "Newbie");

        // 2번 직원: E, D, N, W + 나머지 26일 OFF. W는 휴무 합계에 들어간다.
        Assert.Equal("W", Value(2, "4일"));
        Assert.Equal("1", Value(2, "D 합계"));
        Assert.Equal("1", Value(2, "E 합계"));
        Assert.Equal("1", Value(2, "N 합계"));
        Assert.Equal("0", Value(2, "M 합계"));
        Assert.Equal("27", Value(2, "OFF 합계"));
        Assert.Equal("3", Value(2, "총 근무"));

        // 지정하지 않은 날은 OFF로 채운다.
        Assert.Equal(ShiftCodes.Off, Value(3, "2일"));
        Assert.Equal("28", Value(3, "OFF 합계"));
    }

    [Fact]
    public void Export_AppendsDailySummaryRowsAtBottom()
    {
        var rows = ExportSample();
        var header = rows[0].ToList();

        // 머리글 1행 + 직원 3행 + 일별 집계 5행
        Assert.Equal(1 + Staff.Count + 5, rows.Count);
        var summary = rows.Skip(1 + Staff.Count).ToList();
        Assert.Equal(
            ["일일 D 근무자 수", "일일 E 근무자 수", "일일 N 근무자 수", "일일 M 근무자 수", "일일 OFF 수"],
            summary.Select(r => r[header.IndexOf("이름")]));

        string Count(int summaryRow, int day) => summary[summaryRow][header.IndexOf($"{day}일")];

        // 1일: D(1번), E(2번), N(3번)
        Assert.Equal(["1", "1", "1", "0", "0"], Enumerable.Range(0, 5).Select(i => Count(i, 1)));
        // 4일: M(1번), W(2번), OFF(3번) → W도 휴무로 센다.
        Assert.Equal(["0", "0", "0", "1", "2"], Enumerable.Range(0, 5).Select(i => Count(i, 4)));
        // 30일: 모두 OFF
        Assert.Equal(["0", "0", "0", "0", "3"], Enumerable.Range(0, 5).Select(i => Count(i, 30)));
    }

    // 날짜 열의 셀을 (직원 행, 날짜)로 찾는다. 행 0은 머리글이다.
    private (List<List<XlsxTestFile.Cell>> Rows, List<string> Header) ExportSampleStyled()
    {
        string path = NewPath();
        _service.ExportScheduleToExcel(path, Year, Month, Staff, SampleAssignments());
        var rows = XlsxTestFile.ReadFirstSheetWithStyles(path);
        return (rows, rows[0].Select(c => c.Text).ToList());
    }

    [Theory]
    [InlineData(ShiftCodes.Evening, "FFFF9900", false, null)]
    [InlineData(ShiftCodes.Night, "FFFFFF00", false, null)]
    [InlineData(ShiftCodes.Mid, "FF2F5597", true, "FFFFFFFF")]
    public void Export_ColorsShiftCellsAsRequired(string shift, string fill, bool bold, string? fontColor)
    {
        var (rows, header) = ExportSampleStyled();
        var dayColumns = Enumerable.Range(1, Days).Select(d => header.IndexOf($"{d}일")).ToList();

        var cells = rows.Skip(1).Take(Staff.Count)
            .SelectMany(r => dayColumns.Select(c => r[c]))
            .Where(c => c.Text == shift)
            .ToList();

        Assert.NotEmpty(cells);
        // 색을 입혀도 원래 서식(테두리)은 색을 입히지 않은 일별 집계 칸과 같아야 한다.
        string? plainBorder = rows[1 + Staff.Count][header.IndexOf("1일")].Style.Border;
        Assert.NotNull(plainBorder);
        Assert.All(cells, cell =>
        {
            Assert.Equal(plainBorder, cell.Style.Border);
            Assert.Equal(fill, cell.Style.FillArgb);
            Assert.Equal(bold, cell.Style.Bold);
            if (fontColor is not null)
            {
                Assert.Equal(fontColor, cell.Style.FontArgb);
            }
            else
            {
                // 기본 글꼴 색을 유지한다. 흰 글씨는 M에만 쓴다.
                Assert.NotEqual("FFFFFFFF", cell.Style.FontArgb);
            }
        });
    }

    [Fact]
    public void Export_FillsOffAndWantedOffAndDayEachWithTheirOwnColor()
    {
        var (rows, header) = ExportSampleStyled();
        XlsxTestFile.CellStyle Style(int row, int day) => rows[row][header.IndexOf($"{day}일")].Style;

        var day = Style(1, 1);       // D
        var off = Style(1, 3);       // OFF
        var wanted = Style(2, 4);    // W

        Assert.Equal(ShiftCodes.Day, rows[1][header.IndexOf("1일")].Text);
        Assert.Equal(ShiftCodes.Off, rows[1][header.IndexOf("3일")].Text);
        Assert.Equal(ShiftCodes.WantedOff, rows[2][header.IndexOf("4일")].Text);

        Assert.Equal("FF4ADE80", day.FillArgb);
        Assert.False(day.Bold);
        Assert.Equal("FFECEDF2", off.FillArgb);
        Assert.Equal("FFFF7AA8", wanted.FillArgb);
        string[] shiftFills = ["FFFF9900", "FFFFFF00", "FF2F5597"];
        Assert.DoesNotContain(day.FillArgb, shiftFills);
        Assert.DoesNotContain(off.FillArgb, shiftFills);
        Assert.DoesNotContain(wanted.FillArgb, shiftFills);
        Assert.Equal(day.Border, off.Border);
        Assert.Equal(day.Border, wanted.Border);
    }

    [Fact]
    public void Export_DoesNotColorNonDayColumnsEvenWhenTheyLookLikeShiftCodes()
    {
        // 이름이 근무 코드와 같은 직원: 날짜 열이 아닌 이름 칸에는 색을 입히면 안 된다.
        List<StaffMemberEntity> staff =
        [
            new() { TenureMonths = 24, Id = 1, Name = ShiftCodes.Evening, Role = NurseRole.General, TeamId = 1 },
            new() { TenureMonths = 24, Id = 2, Name = ShiftCodes.Off, Role = NurseRole.General, TeamId = 1 },
        ];
        string path = NewPath();
        _service.ExportScheduleToExcel(path, Year, Month, staff, new Dictionary<uint, Dictionary<int, string>>
        {
            [1] = new() { [1] = ShiftCodes.Evening },
            [2] = new() { [1] = ShiftCodes.Off },
        });

        var rows = XlsxTestFile.ReadFirstSheetWithStyles(path);
        int nameColumn = rows[0].FindIndex(c => c.Text == "이름");
        int dayColumn = rows[0].FindIndex(c => c.Text == "1일");

        Assert.Equal(ShiftCodes.Evening, rows[1][nameColumn].Text);
        Assert.Equal(ShiftCodes.Off, rows[2][nameColumn].Text);
        Assert.Null(rows[1][nameColumn].Style.FillArgb);
        Assert.Null(rows[2][nameColumn].Style.FillArgb);
        // 같은 행의 날짜 칸에는 색이 입혀져 있어 위 검사가 빈 파일에서 통과한 것이 아님을 보인다.
        Assert.NotNull(rows[1][dayColumn].Style.FillArgb);
        Assert.NotNull(rows[2][dayColumn].Style.FillArgb);
    }

    [Fact]
    public void Export_WritesStyleCountsMatchingChildElements()
    {
        string path = NewPath();
        _service.ExportScheduleToExcel(path, Year, Month, Staff, SampleAssignments());

        Assert.Empty(XlsxTestFile.FindStyleCountMismatches(path));
    }

    // 같은 실패라도 운영체제에 따라 예외 형식이 다르다. 화면은 두 형식을 모두 안내 문구로 바꾼다.
    private void AssertExportFails(string target)
    {
        var error = Record.Exception(() => _service.ExportScheduleToExcel(target, Year, Month, Staff, SampleAssignments()));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString() ?? "예외가 없습니다.");
    }

    [Fact]
    public void Export_ToDirectoryPath_ThrowsAndKeepsExistingEntryWithoutTempFile()
    {
        string target = Path.Combine(_directory, "target.xlsx");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "keep.txt"), "기존");

        AssertExportFails(target);

        Assert.Equal("기존", File.ReadAllText(Path.Combine(target, "keep.txt")));
        Assert.Equal(["target.xlsx"], Directory.GetFileSystemEntries(_directory).Select(Path.GetFileName));
    }

    [Fact]
    public void Export_ToLockedFile_ThrowsAndKeepsOldContentWithoutTempFile()
    {
        // 다른 프로그램이 쓰는 파일은 Windows에서만 교체가 막힌다. 유닉스는 열려 있어도 이름 바꾸기가 되므로 건너뛴다.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string target = NewPath();
        File.WriteAllText(target, "기존 내용");

        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            AssertExportFails(target);
        }

        Assert.Equal("기존 내용", File.ReadAllText(target));
        Assert.Equal([Path.GetFileName(target)], Directory.GetFileSystemEntries(_directory).Select(Path.GetFileName));
    }

    [Fact]
    public void Export_ToReadOnlyFile_ThrowsAndKeepsOldContentWithoutTempFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string target = NewPath();
        File.WriteAllText(target, "기존 내용");
        File.SetAttributes(target, FileAttributes.ReadOnly);
        try
        {
            AssertExportFails(target);

            Assert.Equal("기존 내용", File.ReadAllText(target));
            Assert.Equal([Path.GetFileName(target)], Directory.GetFileSystemEntries(_directory).Select(Path.GetFileName));
        }
        finally
        {
            File.SetAttributes(target, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Export_LeavesDailySummaryRowsUncolored()
    {
        var (rows, header) = ExportSampleStyled();

        // 집계 칸의 숫자는 근무 코드가 아니므로 색이 없어야 한다.
        var summary = rows.Skip(1 + Staff.Count).ToList();
        Assert.Equal(5, summary.Count);
        Assert.All(summary.SelectMany(r => r), cell => Assert.Null(cell.Style.FillArgb));
        Assert.Equal("일일 OFF 수", summary[^1][header.IndexOf("이름")].Text);
        Assert.Equal("3", summary[^1][header.IndexOf("30일")].Text);
    }

    [Fact]
    public void Import_ReadsColoredExportBackToSameValues()
    {
        string path = NewPath();
        var assignments = SampleAssignments();
        _service.ExportScheduleToExcel(path, Year, Month, Staff, assignments);
        Assert.Contains(XlsxTestFile.ReadFirstSheetWithStyles(path).SelectMany(r => r), c => c.Style.FillArgb == "FF2F5597");

        var imported = _service.ImportScheduleFromExcel(path, Year, Month, Staff).Assignments;

        foreach (var staff in Staff)
        {
            for (int day = 1; day <= Days; day++)
            {
                Assert.Equal(assignments[staff.Id].GetValueOrDefault(day, ShiftCodes.Off), imported[staff.Id][day]);
            }
        }
    }

    [Theory]
    [InlineData(XlsxTestFile.StringStorage.Inline)]
    [InlineData(XlsxTestFile.StringStorage.Shared)] // 엑셀에서 저장한 파일의 일반적인 형식
    public void Import_MatchesByNameWhenIdIsMissingAndNormalizesCodes(XlsxTestFile.StringStorage storage)
    {
        string path = NewPath();
        var header = new List<string?> { "이름", "ID" };
        header.AddRange(Enumerable.Range(1, Days).Select(d => $"{d}일"));
        var row = new List<string?> { " 이간호 ", null, "d", " e ", "n", "m", "w", "off", "X", null };
        XlsxTestFile.WriteSimpleSheet(path, [header, row], storage);

        var imported = _service.ImportScheduleFromExcel(path, Year, Month, Staff).Assignments;

        var map = Assert.Single(imported).Value;
        Assert.Equal(2u, imported.Keys.Single());
        Assert.Equal(
            [ShiftCodes.Day, ShiftCodes.Evening, ShiftCodes.Night, ShiftCodes.Mid, ShiftCodes.WantedOff, ShiftCodes.Off],
            Enumerable.Range(1, 6).Select(d => map[d]));
        // 알 수 없는 코드와 빈 칸은 OFF로 읽는다.
        Assert.Equal(ShiftCodes.Off, map[7]);
        Assert.Equal(ShiftCodes.Off, map[8]);
        Assert.Equal(Days, map.Count);
    }

    [Theory]
    [InlineData(XlsxTestFile.StringStorage.Inline)]
    [InlineData(XlsxTestFile.StringStorage.Shared)]
    public void Import_SkipsUnknownAndSummaryRows(XlsxTestFile.StringStorage storage)
    {
        string path = NewPath();
        XlsxTestFile.WriteSimpleSheet(path,
        [
            Header(Days, "ID", "이름"),
            StaffRow("3", "박신입", Days, "N"),
            // 등록되지 않은 직원과 집계 행은 건너뛴다.
            StaffRow("99", "모르는 사람", Days, "D"),
            StaffRow("", "", Days, "D"),
            StaffRow("", "일일 D 근무자 수", Days, "1"),
        ], storage);

        var result = _service.ImportScheduleFromExcel(path, Year, Month, Staff);

        Assert.Equal([3u], result.Assignments.Keys);
        Assert.Equal(ShiftCodes.Night, result.Assignments[3][1]);
        Assert.Equal(["엑셀 3행 모르는 사람", "엑셀 4행(이름·ID 없음)"], result.UnmatchedRows);
    }

    [Fact]
    public void Import_IdAndNamePointingToDifferentStaff_SkipsRowAndReportsIt()
    {
        // 다른 PC의 직원 목록에서는 3번이 이간호였을 수 있다. 어느 쪽이 맞는지 알 수 없으니 누구에게도 주지 않는다.
        var result = ImportRows(Days,
            StaffRow("1", "김수간", Days, "D"),
            StaffRow("3", "이간호", Days, "N"));

        Assert.Equal([1u], result.Assignments.Keys);
        Assert.Equal(["엑셀 3행 이간호(ID 3: 박신입)"], result.ConflictRows);
        Assert.Empty(result.RenamedRows);
    }

    [Fact]
    public void Import_StrangerOnLocalId_NeverGetsAnotherNursesRow()
    {
        // 다른 PC의 파일: 여기 없는 사람이 이간호의 ID를 쓰고, 이간호는 박신입의 ID를 쓴다.
        var result = ImportRows(Days,
            StaffRow("1", "김수간", Days, "D"),
            StaffRow("2", "외부인", Days, "N"),
            StaffRow("3", "이간호", Days, "E"));

        Assert.Equal([1u], result.Assignments.Keys);
        Assert.Equal(["엑셀 3행 외부인(ID 2: 이간호)", "엑셀 4행 이간호(ID 3: 박신입)"], result.ConflictRows);
        Assert.Empty(result.RenamedRows);
    }

    [Fact]
    public void Import_StrangerOnLocalId_WhenOwnerIsElsewhereInFile_UsesOwnersRow()
    {
        // 이간호의 행은 여기에 없는 ID를 쓴다. 이름으로 맞추고, 이간호의 ID를 쓴 외부인의 행은 쓰지 않는다.
        var result = ImportRows(Days,
            StaffRow("2", "외부인", Days, "N"),
            StaffRow("77", "이간호", Days, "E"));

        Assert.Equal([2u], result.Assignments.Keys);
        Assert.Equal(ShiftCodes.Evening, result.Assignments[2][1]);
        Assert.Equal(["엑셀 2행 외부인(ID 2: 이간호)"], result.ConflictRows);
        Assert.Empty(result.DuplicateRows);
    }

    [Fact]
    public void Import_FileWithForeignIds_DoesNotTrustIdAloneOnOtherRows()
    {
        var result = ImportRows(Days,
            StaffRow("1", "외부인", Days, "N"),
            StaffRow("2", "", Days, "D"),
            StaffRow("3", "이간호", Days, "E"),
            StaffRow("", "박신입", Days, "E"));

        Assert.Equal([3u], result.Assignments.Keys);
        Assert.Equal(["엑셀 2행 외부인(ID 1: 김수간)", "엑셀 3행(ID 2: 이간호)", "엑셀 4행 이간호(ID 3: 박신입)"], result.ConflictRows);
    }

    [Fact]
    public void Import_IdMatchesAndNameMatchesNobody_ImportsByIdAndReportsRename()
    {
        var result = ImportRows(Days, StaffRow("2", "이간호(개명)", Days, "N"));

        Assert.Equal(ShiftCodes.Night, result.Assignments[2][1]);
        Assert.Equal(["엑셀 2행 이간호(개명)→이간호"], result.RenamedRows);
        Assert.Empty(result.ConflictRows);
    }

    [Fact]
    public void Import_IdMatchesAndNameIsBlank_ImportsWithoutNotes()
    {
        var result = ImportRows(Days, StaffRow("2", "", Days, "N"));

        Assert.Equal(ShiftCodes.Night, result.Assignments[2][1]);
        Assert.Empty(result.RenamedRows);
        Assert.Empty(result.ConflictRows);
        Assert.Empty(result.UnmatchedRows);
    }

    [Fact]
    public void Import_UnknownOrMissingId_MatchesByNameOnlyWhenExactlyOneStaffHasIt()
    {
        var result = ImportRows(Days,
            StaffRow("99", "이간호", Days, "N"),
            StaffRow("", "박신입", Days, "E"));

        Assert.Equal(ShiftCodes.Night, result.Assignments[2][1]);
        Assert.Equal(ShiftCodes.Evening, result.Assignments[3][1]);
        Assert.Empty(result.UnmatchedRows);
        Assert.Empty(result.AmbiguousRows);
    }

    [Fact]
    public void Import_UnknownOrMissingIdWithSharedName_IsAmbiguousAndSkipped()
    {
        StaffMemberEntity[] twins =
        [
            new() { TenureMonths = 24, Id = 1, Name = "김간호", Role = NurseRole.General, TeamId = 1 },
            new() { TenureMonths = 24, Id = 2, Name = "김간호", Role = NurseRole.General, TeamId = 2 },
            new() { TenureMonths = 24, Id = 3, Name = "박신입", Role = NurseRole.Newbie, TeamId = 2 },
        ];
        string path = NewPath();
        XlsxTestFile.WriteSimpleSheet(path,
        [
            Header(Days, "ID", "이름"),
            StaffRow("", "김간호", Days, "D"),
            StaffRow("99", "김간호", Days, "E"),
            // ID가 맞으면 이름이 같은 직원이 여럿이어도 ID의 직원이 받는다.
            StaffRow("2", "김간호", Days, "N"),
            StaffRow("3", "박신입", Days, "D"),
        ]);

        var result = _service.ImportScheduleFromExcel(path, Year, Month, twins);

        Assert.Equal(["엑셀 2행 김간호", "엑셀 3행 김간호"], result.AmbiguousRows);
        Assert.Equal([2u, 3u], result.Assignments.Keys.Order());
        Assert.Equal(ShiftCodes.Night, result.Assignments[2][1]);
        Assert.Empty(result.ConflictRows);
    }

    [Fact]
    public void Import_RowWithShiftsButNoNameOrId_IsReportedWithExcelRowNumber()
    {
        var result = ImportRows(Days,
            StaffRow("1", "김수간", Days, "D"),
            // 모든 칸이 빈 행은 건너뛰되 행 번호는 세어야 한다.
            ["", "", .. Enumerable.Repeat<string?>("", Days)],
            StaffRow("", "", Days, "N"));

        Assert.Equal(["엑셀 4행(이름·ID 없음)"], result.UnmatchedRows);
        Assert.Equal([1u], result.Assignments.Keys);
    }

    [Fact]
    public void Import_RowWithOnlyAnId_IsMatchedOrReportedById()
    {
        var result = ImportRows(Days,
            StaffRow("2", "", Days, "N"),
            StaffRow("99", "", Days, "D"));

        Assert.Equal([2u], result.Assignments.Keys);
        Assert.Equal(["엑셀 3행(ID 99)"], result.UnmatchedRows);
    }

    [Fact]
    public void Import_HeadersWithSpacesAndLowerCaseId_AreRecognized()
    {
        string path = NewPath();
        XlsxTestFile.WriteSimpleSheet(path,
        [
            [" id ", " 이름", .. Enumerable.Range(1, Days).Select(d => $" {d}일 ")],
            StaffRow("2", "이간호", Days, "N"),
        ]);

        var result = _service.ImportScheduleFromExcel(path, Year, Month, Staff);

        Assert.Equal(ShiftCodes.Night, result.Assignments[2][1]);
    }

    [Fact]
    public void Import_DuplicateDayHeader_IsRejected()
    {
        string path = NewPath();
        XlsxTestFile.WriteSimpleSheet(path,
        [
            [.. Header(Days, "ID", "이름"), "5일"],
            StaffRow("2", "이간호", Days, "N"),
        ]);

        var error = Assert.Throws<RosterImportException>(() => _service.ImportScheduleFromExcel(path, Year, Month, Staff));

        Assert.Equal(FileErrors.ImportDuplicateDayColumnCode, error.Error.Code);
        Assert.Equal(5, error.Error.Screen["day"]);
    }

    [Fact]
    public void Import_FileWithTooManyRows_StopsWithItsOwnMessage()
    {
        string path = NewPath();
        var rows = new List<IReadOnlyList<string?>> { Header(Days, "ID", "이름") };
        rows.AddRange(Enumerable.Repeat<IReadOnlyList<string?>>(StaffRow("2", "이간호", Days, "N"), 1200));
        XlsxTestFile.WriteSimpleSheet(path, rows);

        var error = Assert.Throws<RosterImportException>(() => _service.ImportScheduleFromExcel(path, Year, Month, Staff));

        Assert.Equal(FileErrors.ImportTooManyRowsCode, error.Error.Code);
        Assert.Equal(1000, error.Error.Screen["maxRows"]);
    }

    private static List<string?> Header(int days, params string[] leading) =>
        [.. leading, .. Enumerable.Range(1, days).Select(d => $"{d}일")];

    private static List<string?> StaffRow(string id, string name, int days, params string[] firstDays) =>
        [id, name, .. Enumerable.Range(1, days).Select(d => d <= firstDays.Length ? firstDays[d - 1] : ShiftCodes.Off)];

    private RosterImportResult ImportRows(int days, params List<string?>[] rows)
    {
        string path = NewPath();
        XlsxTestFile.WriteSimpleSheet(path, [Header(days, "ID", "이름"), .. rows]);
        return _service.ImportScheduleFromExcel(path, Year, Month, Staff);
    }

    [Fact]
    public void Import_ExportedFile_HasNothingSkipped()
    {
        string path = NewPath();
        _service.ExportScheduleToExcel(path, Year, Month, Staff, SampleAssignments());

        var result = _service.ImportScheduleFromExcel(path, Year, Month, Staff);

        // 내보낸 파일 맨 아래의 일별 집계 행은 건너뛴 행으로 세지 않는다.
        Assert.Empty(result.UnmatchedRows);
        Assert.Empty(result.DuplicateRows);
        Assert.Empty(result.UnknownCodes);
        Assert.Empty(result.MissingStaff);
    }

    [Fact]
    public void Import_RejectsFileOfMonthWithDifferentNumberOfDays()
    {
        string path = NewPath();
        _service.ExportScheduleToExcel(path, 2026, 7, Staff, new Dictionary<uint, Dictionary<int, string>>()); // 31일

        var error = Assert.Throws<RosterImportException>(() => _service.ImportScheduleFromExcel(path, Year, Month, Staff)); // 30일

        Assert.Equal(FileErrors.ImportWrongMonthCode, error.Error.Code);
        Assert.Equal(31, error.Error.Screen["fileDays"]);
        Assert.Equal(30, error.Error.Screen["daysInMonth"]);
    }

    [Fact]
    public void Import_RejectsFebruaryFileForLeapYearFebruary()
    {
        string path = NewPath();
        _service.ExportScheduleToExcel(path, 2027, 2, Staff, new Dictionary<uint, Dictionary<int, string>>()); // 28일

        Assert.Throws<RosterImportException>(() => _service.ImportScheduleFromExcel(path, 2028, 2, Staff)); // 29일
    }

    [Fact]
    public void Import_CannotTellMonthsWithSameNumberOfDaysApart()
    {
        // 파일에 연·월이 없으므로 일수가 같은 달(6월과 9월)은 구분하지 못하고 그대로 읽는다.
        string path = NewPath();
        _service.ExportScheduleToExcel(path, 2026, 9, Staff, SampleAssignments());

        var result = _service.ImportScheduleFromExcel(path, 2026, 6, Staff);

        Assert.Equal(3, result.Assignments.Count);
    }

    [Fact]
    public void Import_MissingFile_ThrowsIOException()
    {
        Assert.ThrowsAny<IOException>(() => _service.ImportScheduleFromExcel(NewPath(), Year, Month, Staff));
    }

    [Fact]
    public void Import_FileLockedByAnotherProgram_ThrowsIOException()
    {
        string path = NewPath();
        _service.ExportScheduleToExcel(path, Year, Month, Staff, SampleAssignments());

        // 다른 프로그램이 읽기도 막고 연 파일. 엑셀이 열어 둔 파일(읽기 공유)은 읽을 수 있어야 한다.
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            Assert.Equal(3, _service.ImportScheduleFromExcel(path, Year, Month, Staff).Assignments.Count);
        }

        if (!OperatingSystem.IsWindows())
        {
            return; // 유닉스는 공유 모드로 읽기를 막지 않는다.
        }

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => _service.ImportScheduleFromExcel(path, Year, Month, Staff));
        }
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("text")]
    [InlineData("truncated")]
    public void Import_NonXlsxOrCorruptFile_ThrowsReadableError(string kind)
    {
        string path = NewPath();
        switch (kind)
        {
            case "empty": File.WriteAllBytes(path, []); break;
            case "text": File.WriteAllText(path, "이름,ID\n김수간,1\n"); break;
            default:
                _service.ExportScheduleToExcel(path, Year, Month, Staff, SampleAssignments());
                byte[] bytes = File.ReadAllBytes(path);
                File.WriteAllBytes(path, bytes[..(bytes.Length / 2)]);
                break;
        }

        var error = Assert.Throws<RosterImportException>(() => _service.ImportScheduleFromExcel(path, Year, Month, Staff));

        Assert.Equal(FileErrors.ImportNotXlsxCode, error.Error.Code);
        Assert.NotNull(error.Error.Cause); // 읽기 라이브러리의 원본 예외를 버리지 않는다.
        Assert.NotNull(error.Error.Cause.StackTrace); // 새로 만든 예외가 아니라 실제로 던져진 예외다.
        Assert.Same(error.Error.Cause, error.InnerException);
    }

    [Fact]
    public void Import_FileWithoutNameAndIdColumns_IsRejected()
    {
        string path = NewPath();
        XlsxTestFile.WriteSimpleSheet(path, [Header(Days, "직원", "비고"), ["김수간", "메모"]]);

        var error = Assert.Throws<RosterImportException>(() => _service.ImportScheduleFromExcel(path, Year, Month, Staff));

        Assert.Equal(FileErrors.ImportNoNameOrIdColumnCode, error.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Import_FileWithoutContiguousDayColumns_IsRejected(int skippedDay)
    {
        string path = NewPath();
        var header = Header(Days, "ID", "이름");
        if (skippedDay > 0)
        {
            header.Remove($"{skippedDay}일");
        }
        else
        {
            header.RemoveAll(h => h!.EndsWith('일'));
        }

        XlsxTestFile.WriteSimpleSheet(path, [header, StaffRow("1", "김수간", header.Count - 2)]);

        var error = Assert.Throws<RosterImportException>(() => _service.ImportScheduleFromExcel(path, Year, Month, Staff));

        Assert.Equal(FileErrors.ImportNoDayColumnsCode, error.Error.Code);
    }

    [Fact]
    public void Import_ReportsRowsThatMatchNoStaff()
    {
        var result = ImportRows(Days,
            StaffRow("1", "김수간", Days, "D"),
            StaffRow("99", "모르는사람", Days, "N"),
            StaffRow("", "퇴사자", Days, "E"));

        Assert.Equal(["엑셀 3행 모르는사람", "엑셀 4행 퇴사자"], result.UnmatchedRows);
        Assert.Equal([1u], result.Assignments.Keys);
    }

    [Fact]
    public void Import_FileWithNoMatchingStaff_IsRejected()
    {
        var error = Assert.Throws<RosterImportException>(() => ImportRows(Days, StaffRow("99", "모르는사람", Days, "N")));

        Assert.Equal(FileErrors.ImportNoMatchingStaffCode, error.Error.Code);
        Assert.Equal(1, error.Error.Screen["skippedRows"]);
    }

    [Fact]
    public void Import_FileWithOnlySkippedRows_CountsEveryKindOfSkippedRow()
    {
        var error = Assert.Throws<RosterImportException>(() => ImportRows(Days,
            StaffRow("99", "모르는사람", Days, "N"), // 일치하는 직원 없음
            StaffRow("3", "이간호", Days, "N"))); // 이름은 이간호, ID는 박신입의 것

        Assert.Equal(FileErrors.ImportNoMatchingStaffCode, error.Error.Code);
        Assert.Equal(2, error.Error.Screen["skippedRows"]);
    }

    [Fact]
    public void Import_FileWithoutStaffRows_IsRejected()
    {
        var error = Assert.Throws<RosterImportException>(() => ImportRows(Days));

        Assert.Equal(FileErrors.ImportNoStaffRowsCode, error.Error.Code);
    }

    [Fact]
    public void Import_ReportsStaffMissingFromFile()
    {
        var result = ImportRows(Days, StaffRow("1", "김수간", Days, "D"));

        Assert.Equal([2u, 3u], result.MissingStaff.Select(s => s.Id));
        Assert.DoesNotContain(2u, result.Assignments.Keys);
    }

    [Fact]
    public void Import_ReportsUnknownShiftCodesAndReadsThemAsOff()
    {
        var result = ImportRows(Days, StaffRow("2", "이간호", Days, "D", "X", "휴가", "/"));

        Assert.Equal(["이간호 2일 'X'", "이간호 3일 '휴가'"], result.UnknownCodes);
        Assert.Equal([ShiftCodes.Day, ShiftCodes.Off, ShiftCodes.Off, ShiftCodes.Off], Enumerable.Range(1, 4).Select(d => result.Assignments[2][d]));
    }

    [Fact]
    public void Import_ReportsRepeatedStaffRowAndKeepsFirst()
    {
        var result = ImportRows(Days,
            StaffRow("1", "김수간", Days, "D"),
            StaffRow("1", "김수간", Days, "N"));

        Assert.Equal(["엑셀 3행 김수간"], result.DuplicateRows);
        Assert.Equal(ShiftCodes.Day, result.Assignments[1][1]);
    }

    [Fact]
    public void Import_DoesNotChangeStaffList()
    {
        var before = Staff.Select(s => (s.Id, s.Name, s.Role, s.TeamId, s.MaxConsecutiveDays)).ToList();

        ImportRows(Days, StaffRow("1", "김수간", Days, "D"), StaffRow("99", "모르는사람", Days, "N"));

        Assert.Equal(before, Staff.Select(s => (s.Id, s.Name, s.Role, s.TeamId, s.MaxConsecutiveDays)));
    }
}

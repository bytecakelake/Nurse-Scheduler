using NurseScheduler.Models;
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
        new() { Id = 1, Name = "김수간", Role = NurseRole.Leader, Team = NurseTeam.Team1 },
        new() { Id = 2, Name = "이간호", Role = NurseRole.General, Team = NurseTeam.Team1 },
        new() { Id = 3, Name = "박신입", Role = NurseRole.Newbie, Team = NurseTeam.Team2 },
    ];

    public ExcelServiceTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private string NewPath() => Path.Combine(_directory, $"{Guid.NewGuid():N}.xlsx");

    private static Dictionary<uint, Dictionary<int, string>> SampleAssignments() => new()
    {
        [1] = new() { [1] = ShiftCodes.Day, [2] = ShiftCodes.Night, [3] = ShiftCodes.Off, [4] = ShiftCodes.Mid },
        [2] = new() { [1] = ShiftCodes.Evening, [2] = ShiftCodes.Day, [3] = ShiftCodes.Night, [4] = ShiftCodes.WantedOff },
        // 3번 직원은 일부 날짜만 지정한다. 나머지는 OFF로 내보내야 한다.
        [3] = new() { [1] = ShiftCodes.Night, [5] = ShiftCodes.Evening },
    };

    private List<List<XlsxTestFile.Cell>> ExportSample()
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
        var imported = _service.ImportScheduleFromExcel(path, Year, Month, Staff);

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
    public void Export_WritesHeaderInFixedOrder()
    {
        var header = ExportSample()[0].Select(c => c.Text).ToList();

        var expected = new List<string> { "ID", "이름", "팀", "역할" };
        expected.AddRange(Enumerable.Range(1, Days).Select(d => $"{d}일"));
        expected.AddRange(["D 합계", "E 합계", "N 합계", "M 합계", "OFF 합계", "총 근무"]);
        Assert.Equal(expected, header);
    }

    [Fact]
    public void Export_WritesStaffRowsWithPerPersonTotals()
    {
        var rows = ExportSample();
        var header = rows[0].Select(c => c.Text).ToList();
        string Value(int row, string column) => rows[row][header.IndexOf(column)].Text;

        // 머리글 다음에 직원이 입력 순서대로 나온다.
        Assert.Equal(["1", "2", "3"], new[] { Value(1, "ID"), Value(2, "ID"), Value(3, "ID") });
        Assert.Equal("김수간", Value(1, "이름"));
        Assert.Equal("Team1", Value(1, "팀"));
        Assert.Equal("Leader", Value(1, "역할"));
        Assert.Equal("Newbie", Value(3, "역할"));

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
        var header = rows[0].Select(c => c.Text).ToList();

        // 머리글 1행 + 직원 3행 + 일별 집계 5행
        Assert.Equal(1 + Staff.Count + 5, rows.Count);
        var summary = rows.Skip(1 + Staff.Count).ToList();
        Assert.Equal(
            ["일일 D 근무자 수", "일일 E 근무자 수", "일일 N 근무자 수", "일일 M 근무자 수", "일일 OFF 수"],
            summary.Select(r => r[header.IndexOf("이름")].Text));

        string Count(int summaryRow, int day) => summary[summaryRow][header.IndexOf($"{day}일")].Text;

        // 1일: D(1번), E(2번), N(3번)
        Assert.Equal(["1", "1", "1", "0", "0"], Enumerable.Range(0, 5).Select(i => Count(i, 1)));
        // 4일: M(1번), W(2번), OFF(3번) → W도 휴무로 센다.
        Assert.Equal(["0", "0", "0", "1", "2"], Enumerable.Range(0, 5).Select(i => Count(i, 4)));
        // 30일: 모두 OFF
        Assert.Equal(["0", "0", "0", "0", "3"], Enumerable.Range(0, 5).Select(i => Count(i, 30)));
    }

    [Theory]
    [InlineData(ShiftCodes.Evening, "FFFF9900", false, null)]
    [InlineData(ShiftCodes.Night, "FFFFFF00", false, null)]
    [InlineData(ShiftCodes.Mid, "FF2F5597", true, "FFFFFFFF")]
    public void Export_ColorsShiftCellsAsRequired(string shift, string fill, bool bold, string? fontColor)
    {
        var rows = ExportSample();
        var header = rows[0].Select(c => c.Text).ToList();
        var dayColumns = Enumerable.Range(1, Days).Select(d => header.IndexOf($"{d}일")).ToList();

        var cells = rows.Skip(1).Take(Staff.Count)
            .SelectMany(r => dayColumns.Select(c => r[c]))
            .Where(c => c.Text == shift)
            .ToList();

        Assert.NotEmpty(cells);
        Assert.All(cells, cell =>
        {
            Assert.Equal(fill, cell.Style.FillArgb);
            Assert.Equal(bold, cell.Style.Bold);
            if (fontColor is not null)
            {
                Assert.Equal(fontColor, cell.Style.FontArgb);
            }
        });
    }

    [Fact]
    public void Export_HighlightsOffAndWantedOffDifferentlyAndLeavesDayPlain()
    {
        var rows = ExportSample();
        var header = rows[0].Select(c => c.Text).ToList();
        XlsxTestFile.CellStyle Style(int row, int day) => rows[row][header.IndexOf($"{day}일")].Style;

        var day = Style(1, 1);       // D
        var off = Style(1, 3);       // OFF
        var wanted = Style(2, 4);    // W

        Assert.Null(day.FillArgb);
        Assert.NotNull(off.FillArgb);
        Assert.NotNull(wanted.FillArgb);
        Assert.NotEqual(off.FillArgb, wanted.FillArgb);
        Assert.DoesNotContain(off.FillArgb, new[] { "FFFF9900", "FFFFFF00", "FF2F5597" });
        Assert.DoesNotContain(wanted.FillArgb, new[] { "FFFF9900", "FFFFFF00", "FF2F5597" });

        // 이름 같은 날짜 외 열은 근무 코드 색을 입히지 않는다.
        Assert.Null(rows[1][header.IndexOf("이름")].Style.FillArgb);
    }

    [Fact]
    public void Export_EmphasizesDailySummaryRows()
    {
        var rows = ExportSample();
        var header = rows[0].Select(c => c.Text).ToList();

        foreach (var row in rows.Skip(1 + Staff.Count))
        {
            Assert.True(row[header.IndexOf("이름")].Style.Bold);
            Assert.True(row[header.IndexOf("1일")].Style.Bold);
        }

        Assert.False(rows[1][header.IndexOf("이름")].Style.Bold);
    }

    [Fact]
    public void Import_MatchesByNameWhenIdIsMissingAndNormalizesCodes()
    {
        string path = NewPath();
        var header = new List<string?> { "이름", "ID" };
        header.AddRange(Enumerable.Range(1, Days).Select(d => $"{d}일"));
        var row = new List<string?> { " 이간호 ", null, "d", " e ", "n", "m", "w", "off", "X", null };
        XlsxTestFile.WriteSimpleSheet(path, [header, row]);

        var imported = _service.ImportScheduleFromExcel(path, Year, Month, Staff);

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

    [Fact]
    public void Import_PrefersIdOverNameAndSkipsUnknownAndSummaryRows()
    {
        string path = NewPath();
        var header = new List<string?> { "ID", "이름", "1일" };
        XlsxTestFile.WriteSimpleSheet(path,
        [
            header,
            // ID가 3이면 이름이 달라도 3번 직원으로 본다(이름 변경 대비).
            ["3", "개명한 신입", "N"],
            // 등록되지 않은 직원과 집계 행은 건너뛴다.
            ["99", "모르는 사람", "D"],
            [null, "일일 D 근무자 수", "1"],
        ]);

        var imported = _service.ImportScheduleFromExcel(path, Year, Month, Staff);

        Assert.Equal([3u], imported.Keys);
        Assert.Equal(ShiftCodes.Night, imported[3][1]);
    }

    [Fact]
    public void Import_ReadsOnlyDaysOfTargetMonth()
    {
        string path = NewPath();
        _service.ExportScheduleToExcel(path, 2026, 7, Staff, new Dictionary<uint, Dictionary<int, string>> // 31일
        {
            [1] = new() { [31] = ShiftCodes.Night },
        });

        var imported = _service.ImportScheduleFromExcel(path, Year, Month, Staff); // 30일

        Assert.Equal(Days, imported[1].Count);
        Assert.False(imported[1].ContainsKey(31));
    }
}

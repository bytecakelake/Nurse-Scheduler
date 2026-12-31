using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services.Errors;
using NurseScheduler.ViewModels.Errors;
using Xunit;

namespace NurseScheduler.Tests;

public class ErrorObjectTests
{
    private const string Kept = " 화면의 스케줄은 그대로 두었습니다.";
    private static readonly Exception Cause = new InvalidOperationException("원본 예외");

    private static readonly ValidationWarning[] Violations =
    [
        new() { StaffMemberId = 4, StaffName = "박일반", Day = 10, RuleName = "연속 근무", Message = "'박일반'이 10일에 5일째 연속 근무합니다.", IsHardViolation = true },
        new() { StaffMemberId = 2, StaffName = "김수간", Day = 3, RuleName = "연속 근무", Message = "'김수간'이 3일에 5일째 연속 근무합니다.", IsHardViolation = true },
        new() { StaffMemberId = 4, StaffName = "박일반", Day = 11, RuleName = "밤 근무 뒤 휴무", Message = "'박일반'이 11일에 쉬지 못합니다.", IsHardViolation = true },
    ];

    // 코드와 문구 전체. 코드가 바뀌거나 문구가 달라지면 여기서 걸린다.
    public static TheoryData<string, AppError, string> AllErrors() => new()
    {
        { "storage.save-roster-failed", StorageErrors.SaveRosterFailed(2026, 5, StorageErrors.ShownAfterSaveFailure.Nothing, Cause),
            "근무표를 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요. (원인: 원본 예외)" },
        { "storage.save-roster-failed", StorageErrors.SaveRosterFailed(2026, 5, StorageErrors.ShownAfterSaveFailure.PreviousRoster, Cause),
            "근무표를 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요. 이전에 저장된 근무표를 그대로 보여 줍니다. (원인: 원본 예외)" },
        { "storage.save-roster-failed", StorageErrors.SaveRosterFailed(2026, 5, StorageErrors.ShownAfterSaveFailure.Cleared, Cause),
            "근무표를 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요. 저장된 근무표도 읽지 못해 화면을 비웠습니다. (원인: 원본 예외)" },
        { "storage.roster-changed", StorageErrors.RosterChanged(2026, 5),
            "다른 곳에서 2026년 5월 근무표가 바뀌어 저장하지 않았습니다. 현재 근무표를 확인한 뒤 다시 시도해 주세요." },
        { "storage.read-roster-failed", StorageErrors.ReadRosterFailed(2026, 5, StorageErrors.ReadFailedWhile.Showing, Cause),
            "2026년 5월 근무표를 읽지 못했습니다. 아무것도 바꾸지 않았습니다. 잠시 뒤 다른 달로 갔다가 다시 열어 주세요. (원인: 원본 예외)" },
        { "storage.read-roster-failed", StorageErrors.ReadRosterFailed(2026, 5, StorageErrors.ReadFailedWhile.StartingGeneration, Cause),
            "2026년 5월 근무표를 읽지 못해 생성하기를 시작하지 않았습니다. 아무것도 바꾸지 않았습니다. 잠시 뒤 다시 시도해 주세요. (원인: 원본 예외)" },
        { "storage.read-roster-failed", StorageErrors.ReadRosterFailed(2026, 5, StorageErrors.ReadFailedWhile.CheckingResult, Cause),
            "2026년 5월 근무표를 확인할 내용을 읽지 못해 만든 근무표를 저장하지 않았습니다. 아무것도 바꾸지 않았습니다. 잠시 뒤 다시 만들어 주세요. (원인: 원본 예외)" },
        { "storage.read-roster-failed", StorageErrors.ReadRosterFailed(2026, 5, StorageErrors.ReadFailedWhile.Importing, Cause),
            "2026년 5월 근무표를 확인할 내용을 읽지 못해 파일을 불러오지 않았습니다. 아무것도 바꾸지 않았습니다. 잠시 뒤 다시 불러와 주세요. (원인: 원본 예외)" },
        { "storage.read-wanted-offs-failed", StorageErrors.ReadWantedOffsFailed(2026, 5, Cause),
            "2026년 5월 희망 휴무를 읽지 못했습니다. 아무것도 바꾸지 않았습니다. 잠시 뒤 다른 달로 갔다가 다시 열어 주세요. (원인: 원본 예외)" },
        { "storage.saved-but-not-shown", StorageErrors.SavedButNotShown(2026, 5, "5월 근무표를 만들어 저장했습니다", Cause),
            "5월 근무표를 만들어 저장했습니다. 다만 화면에 보이지 못했습니다. 다른 달로 갔다가 다시 열어 주세요. (원인: 원본 예외)" },
        { "storage.delete-staff-failed", StorageErrors.DeleteStaffFailed(7, "김수간", Cause),
            "'김수간'을(를) 삭제하지 못했습니다. 아무것도 지우지 않았습니다. (원인: 원본 예외)" },
        { "storage.save-wanted-off-failed", StorageErrors.SaveWantedOffFailed(7, "김수간", 2026, 5, 12, Cause),
            "'김수간'의 5월 12일 희망 휴무를 저장하지 못했습니다. 칸은 저장된 값 그대로입니다. (원인: 원본 예외)" },
        { "settings.save-failed", SettingsErrors.SaveFailed(AppSettings.TableDensityName, Cause),
            "표 밀도 설정을 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요. 화면의 값은 바꾸지 않았습니다. (원인: 원본 예외)" },
        { "settings.invalid-value", SettingsErrors.InvalidValue(AppSettings.WorkersName, ["CPU 작업 수는 1~4 사이여야 합니다(지금 9)."]),
            "CPU 코어 설정을 저장하지 않았습니다. CPU 작업 수는 1~4 사이여야 합니다(지금 9)." },
        { "file.export-empty", FileErrors.ExportEmpty(), "내보낼 스케줄이 없습니다." },
        { "file.export-write-failed", FileErrors.ExportWriteFailed(@"C:\근무표\5월.xlsx", Cause),
            @"스케줄 파일을 저장하지 못했습니다. 다른 프로그램에서 파일을 열어 두었거나 저장 권한이 없는지 확인해 주세요: C:\근무표\5월.xlsx" },
        { "file.open-failed", FileErrors.OpenFailed(@"C:\근무표\5월.xlsx", Cause),
            @"파일이나 폴더를 열지 못했습니다. 직접 찾아서 열어 주세요: C:\근무표\5월.xlsx" },
        { "file.import-busy", FileErrors.ImportBusy(), "스케줄을 계산하는 중이거나 다른 파일을 읽는 중에는 파일을 불러올 수 없습니다." },
        { "file.import-not-found", FileErrors.ImportNotFound(), "지정한 파일이 존재하지 않습니다." },
        { "file.import-read-failed", FileErrors.ImportReadFailed("a.xlsx", Cause),
            "스케줄 파일을 읽지 못했습니다. 다른 프로그램에서 파일을 잠가 두었거나 읽기 권한이 없는지 확인해 주세요: a.xlsx" + Kept },
        { "file.import-not-xlsx", FileErrors.ImportNotXlsx(Cause), "엑셀(.xlsx) 파일이 아니거나 손상되어 읽을 수 없습니다." + Kept },
        { "file.import-too-many-rows", FileErrors.ImportTooManyRows(1000), "행이 1,000개를 넘어 근무표 파일로 보지 않고 읽기를 멈췄습니다." + Kept },
        { "file.import-empty", FileErrors.ImportEmpty(), "파일이 비어 있어 근무표 파일로 읽을 수 없습니다." + Kept },
        { "file.import-duplicate-day-column", FileErrors.ImportDuplicateDayColumn(5),
            "'5일' 열이 두 번 이상 있어 어느 열이 맞는지 알 수 없어 불러오지 않았습니다." + Kept },
        { "file.import-no-name-or-id-column", FileErrors.ImportNoNameOrIdColumn(), "'이름' 또는 'ID' 열이 없어 근무표 파일로 읽을 수 없습니다." + Kept },
        { "file.import-no-day-columns", FileErrors.ImportNoDayColumns(),
            "'1일', '2일'처럼 1일부터 이어지는 날짜 열이 없어 근무표 파일로 읽을 수 없습니다." + Kept },
        { "file.import-wrong-month", FileErrors.ImportWrongMonth(31, 30),
            "파일은 31일까지 있는데 선택한 달은 30일까지여서 다른 달의 파일로 보고 불러오지 않았습니다." + Kept },
        { "file.import-no-staff-rows", FileErrors.ImportNoStaffRows(), "파일에 직원 행이 없어 불러오지 않았습니다." + Kept },
        { "file.import-no-matching-staff", FileErrors.ImportNoMatchingStaff(3),
            "파일의 이름·ID와 일치하는 직원이 없어 불러오지 않았습니다. (맞지 않는 행 3개)" + Kept },
        { "file.import-no-matching-staff", FileErrors.ImportNoMatchingStaff(1, ["엑셀 2행 나(ID 1: 옛직원, 이 달에는 퇴사한 직원)"]),
            "파일의 이름·ID와 일치하는 직원이 없어 불러오지 않았습니다. (맞지 않는 행 1개) ID와 이름이 서로 다른 직원을 가리켜 건너뛴 행: 엑셀 2행 나(ID 1: 옛직원, 이 달에는 퇴사한 직원)." + Kept },
        { "file.import-saved-but-not-shown", FileErrors.ImportSavedButNotShown(2026, 5, Cause),
            "5월 근무표는 저장했지만 화면에 보이지 못했습니다. 다른 달로 갔다가 다시 열어 주세요." },
        { "file.import-saved-but-not-shown", FileErrors.ImportSavedButNotShown(2026, 5, Cause, "확인할 내용 2건이 있습니다. 희망 휴무인데 근무가 있는 칸: 김 20일 D"),
            "5월 근무표는 저장했지만 화면에 보이지 못했습니다. 다른 달로 갔다가 다시 열어 주세요. 확인할 내용 2건이 있습니다. 희망 휴무인데 근무가 있는 칸: 김 20일 D." },
        { "file.import-changed-while-reading", FileErrors.ImportChangedWhileReading(),
            "파일을 읽는 동안 달이나 직원이 바뀌었거나 계산이 시작되어 불러오지 않았습니다." + Kept },
        { "file.import-prompt-open", FileErrors.ImportPromptOpen(),
            "다른 질문이 열려 있어 파일을 불러오지 않았습니다. 질문에 답한 뒤 다시 불러와 주세요." },
        { "file.import-changed-while-asking", FileErrors.ImportChangedWhileAsking(GenerationErrors.ChangedInput.WantedOffs),
            "불러오는 동안 희망 휴무가 바뀌어 저장하지 않았습니다. 다시 불러와 주세요." },
        { "file.import-changed-while-asking", FileErrors.ImportChangedWhileAsking(GenerationErrors.ChangedInput.Staff),
            "불러오는 동안 직원 정보가 바뀌어 저장하지 않았습니다. 다시 불러와 주세요." },
        { "file.import-changed-while-asking", FileErrors.ImportChangedWhileAsking(GenerationErrors.ChangedInput.Teams | GenerationErrors.ChangedInput.WantedOffs),
            "불러오는 동안 팀, 희망 휴무가 바뀌어 저장하지 않았습니다. 다시 불러와 주세요." },
        { "file.import-changed-while-asking", FileErrors.ImportChangedWhileAsking(GenerationErrors.ChangedInput.Staff | GenerationErrors.ChangedInput.Teams),
            "불러오는 동안 직원 정보, 팀이 바뀌어 저장하지 않았습니다. 다시 불러와 주세요." },
        { "generation.invalid-settings", GenerationErrors.InvalidSettings(2), "근무표 만들기 설정이 올바르지 않습니다." },
        { "generation.model-failed", GenerationErrors.ModelFailed("ModelInvalid", "first", 2026, 5),
            "근무표 모델을 만들지 못했습니다(솔버 상태: ModelInvalid). 개발자에게 알려 주세요." },
        { "generation.rule-check-failed", GenerationErrors.RuleCheckFailed(Violations, 2026, 5),
            "근무표를 만들었지만 규칙 검사에서 위반이 나와 쓰지 않았습니다. 프로그램 오류이니 개발자에게 알려 주세요." },
        { "generation.result-breaks-rules", GenerationErrors.ResultBreaksRules(Violations, 2026, 5, savedRosterKept: false),
            "만든 근무표가 근무 규칙을 3건 어겨 저장하지 않았습니다. '박일반'이 10일에 5일째 연속 근무합니다." },
        { "generation.result-breaks-rules", GenerationErrors.ResultBreaksRules(Violations, 2026, 5, savedRosterKept: true),
            "만든 근무표가 근무 규칙을 3건 어겨 저장하지 않았습니다. 저장된 근무표는 그대로입니다. '박일반'이 10일에 5일째 연속 근무합니다." },
        { "generation.solver-failed", GenerationErrors.SolverFailed(2026, 5, savedRosterKept: false, new DllNotFoundException()),
            "근무표를 만드는 중 프로그램 오류가 나서 만들지 못했습니다. 다시 만들어 보고, 같은 오류가 나면 진단 로그를 개발자에게 보내 주세요. 설정의 프로그램 정보에서 '로그 폴더 열기'를 누르면 로그가 있는 폴더가 열립니다." },
        { "generation.solver-failed", GenerationErrors.SolverFailed(2026, 5, savedRosterKept: true, new DllNotFoundException()),
            "근무표를 만드는 중 프로그램 오류가 나서 만들지 못했습니다. 저장된 근무표는 그대로입니다. 다시 만들어 보고, 같은 오류가 나면 진단 로그를 개발자에게 보내 주세요. 설정의 프로그램 정보에서 '로그 폴더 열기'를 누르면 로그가 있는 폴더가 열립니다." },
        { "generation.too-few-staff", GenerationErrors.TooFewStaff(5, 6), "최소 6명 이상의 간호사가 필요합니다." },
        { "generation.input-changed-while-asking", GenerationErrors.InputChangedWhileAsking(),
            "묻는 동안 달이나 직원 정보가 바뀌어 만들지 않았습니다. 다시 만들어 주세요." },
        { "generation.input-changed-while-asking", GenerationErrors.InputChangedWhileAsking(teamsChanged: true),
            "묻는 동안 달이나 직원 정보, 팀이 바뀌어 만들지 않았습니다. 다시 만들어 주세요." },
        { "generation.input-changed-while-calculating", GenerationErrors.InputChangedWhileCalculating(GenerationErrors.ChangedInput.Carryover, savedRosterKept: true),
            "스케줄을 계산하는 동안 전월 말 근무가 바뀌어 결과를 쓰지 않았습니다. 저장된 근무표를 그대로 보여 줍니다. 다시 만들어 주세요." },
        { "generation.input-changed-while-calculating", GenerationErrors.InputChangedWhileCalculating(GenerationErrors.ChangedInput.Staff, savedRosterKept: false),
            "스케줄을 계산하는 동안 직원 정보가 바뀌어 결과를 쓰지 않았습니다. 다시 만들어 주세요." },
        { "generation.input-changed-while-calculating", GenerationErrors.InputChangedWhileCalculating(GenerationErrors.ChangedInput.WantedOffs, savedRosterKept: true),
            "스케줄을 계산하는 동안 희망 휴무가 바뀌어 결과를 쓰지 않았습니다. 저장된 근무표를 그대로 보여 줍니다. 다시 만들어 주세요." },
        { "generation.input-changed-while-calculating", GenerationErrors.InputChangedWhileCalculating(GenerationErrors.ChangedInput.NextMonthWantedOffs, savedRosterKept: true),
            "스케줄을 계산하는 동안 다음 달 희망 휴무가 바뀌어 결과를 쓰지 않았습니다. 저장된 근무표를 그대로 보여 줍니다. 다시 만들어 주세요." },
        { "generation.input-changed-while-calculating", GenerationErrors.InputChangedWhileCalculating(GenerationErrors.ChangedInput.NightDelegates, savedRosterKept: false),
            "스케줄을 계산하는 동안 추가 밤 근무자 선택이 바뀌어 결과를 쓰지 않았습니다. 다시 만들어 주세요." },
        { "generation.input-changed-while-calculating",
            GenerationErrors.InputChangedWhileCalculating(GenerationErrors.ChangedInput.Staff | GenerationErrors.ChangedInput.WantedOffs, savedRosterKept: true),
            "스케줄을 계산하는 동안 직원 정보, 희망 휴무가 바뀌어 결과를 쓰지 않았습니다. 저장된 근무표를 그대로 보여 줍니다. 다시 만들어 주세요." },
        { "generation.input-changed-while-calculating",
            GenerationErrors.InputChangedWhileCalculating(GenerationErrors.ChangedInput.Staff | GenerationErrors.ChangedInput.WantedOffs | GenerationErrors.ChangedInput.NightDelegates, savedRosterKept: false),
            "스케줄을 계산하는 동안 직원 정보, 희망 휴무, 추가 밤 근무자 선택이 바뀌어 결과를 쓰지 않았습니다. 다시 만들어 주세요." },
        { "generation.input-changed-while-calculating",
            GenerationErrors.InputChangedWhileCalculating(GenerationErrors.ChangedInput.Teams, savedRosterKept: true),
            "스케줄을 계산하는 동안 팀이 바뀌어 결과를 쓰지 않았습니다. 저장된 근무표를 그대로 보여 줍니다. 다시 만들어 주세요." },
        { "generation.input-changed-while-calculating",
            GenerationErrors.InputChangedWhileCalculating(GenerationErrors.ChangedInput.Staff | GenerationErrors.ChangedInput.Teams, savedRosterKept: false),
            "스케줄을 계산하는 동안 직원 정보, 팀이 바뀌어 결과를 쓰지 않았습니다. 다시 만들어 주세요." },
        { "staff.not-found", StaffErrors.NotFound(7), "간호사를 찾을 수 없습니다. 다른 곳에서 삭제되었는지 확인해 주세요." },
        { "staff.last-work-month-invalid", StaffErrors.LastWorkMonthInvalid(7, 2026, 13), "2026년 13월은 마지막 근무 달로 정할 수 없습니다. 1~9999년의 1~12월 중에서 골라 주세요." },
        { "staff.delete-active", StaffErrors.DeleteActive(7, "김수간"), "'김수간'은(는) 재직 중이라 삭제할 수 없습니다. 먼저 퇴사 처리한 뒤에 삭제해 주세요." },
        { "staff.tenure-invalid", StaffErrors.TenureInvalid(7, 1201), "근속 월수 1201개월은 저장할 수 없습니다. 0~1200 사이의 정수로 입력해 주세요." },
        { "staff.save-failed", StaffErrors.SaveFailed(Cause),
            "직원 정보를 저장하지 못했습니다. 아무것도 바꾸지 않았습니다. 저장 공간과 파일 권한을 확인하고 다른 프로그램이 데이터를 쓰고 있지 않은지 본 뒤 다시 저장해 주세요. (원인: 원본 예외)" },
        { "team.save-failed", TeamErrors.SaveFailed(Cause),
            "팀을 저장하지 못했습니다. 아무것도 바꾸지 않았습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 저장해 주세요. (원인: 원본 예외)" },
        { "team.name-missing", TeamErrors.NameMissing(), "팀 이름을 입력해 주세요." },
        { "team.name-too-long", TeamErrors.NameTooLong(31, 30), "팀 이름은 30자 이하여야 합니다." },
        { "team.name-invalid", TeamErrors.NameInvalid(), "팀 이름에는 줄바꿈 같은 제어 문자를 쓸 수 없습니다." },
        { "team.name-taken", TeamErrors.NameTaken("내과", 3), "같은 이름의 팀이 이미 있습니다: 내과" },
        { "team.not-found", TeamErrors.NotFound(9), "팀을 찾을 수 없습니다. 다른 곳에서 지워졌는지 확인해 주세요." },
        { "team.has-staff", TeamErrors.HasStaff(3, "내과", 4), "'내과'에 재직 중인 간호사 4명이 있어 삭제할 수 없습니다. 간호사를 퇴사 처리하거나 다른 팀으로 옮긴 뒤 삭제해 주세요." },
        { "team.last-team", TeamErrors.LastTeam(3, "내과"), "마지막 남은 팀('내과')은 삭제할 수 없습니다. 근무표에는 팀이 하나 이상 있어야 합니다." },
        { "team.restore-name-taken", TeamErrors.RestoreNameTaken(3, "내과", 5, 7, "김수간"),
            "'김수간'을(를) 되돌릴 수 없습니다. 삭제한 팀의 이름('내과')을 다른 팀이 쓰고 있습니다. 그 팀의 이름을 바꾼 뒤 다시 되돌려 주세요." },
    };

    [Theory]
    [MemberData(nameof(AllErrors))]
    public void EveryError_KeepsItsCodeAndItsExactText(string code, AppError error, string text)
    {
        Assert.Equal(code, error.Code);
        Assert.Equal(ErrorSeverity.Error, error.Severity);
        Assert.Equal(text, ErrorTexts.Describe(error));
    }

    [Fact]
    public void EveryDefinedCode_IsInTheTableAndUnique()
    {
        var defined = new[] { typeof(StorageErrors), typeof(FileErrors), typeof(GenerationErrors), typeof(SettingsErrors), typeof(StaffErrors), typeof(TeamErrors) }
            .SelectMany(t => t.GetFields())
            .Where(f => f.IsLiteral && f.Name.EndsWith("Code"))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.Equal(defined.Count, defined.Distinct().Count());
        Assert.Equal(defined.Order(), AllErrors().Select(row => (string)row[0]).Distinct().Order());
    }

    [Fact]
    public void SaveWantedOffFailure_LogsTheIdsAndTheDayButNotTheName()
    {
        var error = StorageErrors.SaveWantedOffFailed(7, "김수간", 2026, 5, 12, Cause);

        Assert.Equal(7u, error.Log["staffId"]);
        Assert.Equal(12, error.Log["day"]);
        Assert.DoesNotContain("김수간", error.Log.Values.Select(v => v.ToString()));
        Assert.Same(Cause, error.Cause);
    }

    [Fact]
    public void TenureInvalid_LogsOnlyTheStaffId()
    {
        var error = StaffErrors.TenureInvalid(7, -3);

        Assert.Equal(7u, error.Log["staffId"]);
        Assert.Single(error.Log);
        Assert.Equal(-3, error.Screen["months"]);
    }

    [Fact]
    public void DeleteStaffFailure_CarriesTheStaffIdForTheLogAndOnlyTheNameForTheScreen()
    {
        var error = StorageErrors.DeleteStaffFailed(7, "김수간", Cause);

        Assert.Equal(7u, error.Log["staffId"]);
        Assert.DoesNotContain("김수간", error.Log.Values.Select(v => v.ToString()));
        Assert.Equal("김수간", error.Screen["staffName"]);
        Assert.Same(Cause, error.Cause);
    }

    [Fact]
    public void FileErrors_LogTheirNumbersButNeverAPath()
    {
        Assert.Equal(31, FileErrors.ImportWrongMonth(31, 30).Log["fileDays"]);
        Assert.Equal(30, FileErrors.ImportWrongMonth(31, 30).Log["daysInMonth"]);
        Assert.Equal(5, FileErrors.ImportDuplicateDayColumn(5).Log["day"]);
        Assert.Equal(3, FileErrors.ImportNoMatchingStaff(3).Log["skippedRows"]);
        var withNames = FileErrors.ImportNoMatchingStaff(1, ["엑셀 2행 나(ID 1: 옛직원)"]);
        Assert.Equal(1, withNames.Log["skippedRows"]);
        Assert.DoesNotContain(withNames.Log.Values, value => value.ToString()!.Contains("옛직원")); // 이름은 화면에만 보인다.
        Assert.Equal(1000, FileErrors.ImportTooManyRows(1000).Log["maxRows"]);
        Assert.Empty(FileErrors.ExportWriteFailed("a.xlsx", Cause).Log);
        Assert.Empty(FileErrors.ImportReadFailed("a.xlsx", Cause).Log);
    }

    [Fact]
    public void SaveFailure_CarriesTheMonthAndTheOriginalException()
    {
        var error = StorageErrors.SaveRosterFailed(2026, 5, StorageErrors.ShownAfterSaveFailure.Cleared, Cause);

        Assert.Equal(2026, error.Log["year"]);
        Assert.Equal(5, error.Log["month"]);
        Assert.Same(Cause, error.Cause);
    }

    [Fact]
    public void RuleViolationErrors_LogCountsIdsAndRuleNamesButNoNameOrMessage()
    {
        foreach (var error in new[]
        {
            GenerationErrors.RuleCheckFailed(Violations, 2026, 5),
            GenerationErrors.ResultBreaksRules(Violations, 2026, 5, savedRosterKept: true),
        })
        {
            Assert.Equal(3, error.Log["count"]);
            Assert.Equal("2,4", error.Log["staffIds"]);
            Assert.Equal("밤 근무 뒤 휴무,연속 근무", error.Log["rules"]);
            Assert.Equal(2026, error.Log["year"]);
            Assert.Equal(5, error.Log["month"]);
            Assert.DoesNotContain(error.Log.Values, v => v.ToString()!.Contains("박일반") || v.ToString()!.Contains("김수간"));
        }
    }

    [Fact]
    public void OtherGenerationAndStaffErrors_LogOnlyCodesCountsAndStatus()
    {
        Assert.Equal(2, GenerationErrors.InvalidSettings(2).Log["issueCount"]);
        var model = GenerationErrors.ModelFailed("ModelInvalid", "fairness", 2026, 5);
        Assert.Equal("ModelInvalid", model.Log["solverStatus"]);
        Assert.Equal("fairness", model.Log["phase"]);
        Assert.Equal(5, GenerationErrors.TooFewStaff(5, 6).Log["staffCount"]);
        Assert.Equal("Staff, NightDelegates",
            GenerationErrors.InputChangedWhileCalculating(GenerationErrors.ChangedInput.Staff | GenerationErrors.ChangedInput.NightDelegates, true).Log["changed"]);
        Assert.Empty(StaffErrors.SaveFailed(Cause).Log); // 저장 실패는 이름 없이 원인만 담는다.
        Assert.Empty(TeamErrors.SaveFailed(Cause).Log);
    }

    [Fact]
    public void TeamErrors_LogTeamIdsAndCountsButNeverATeamName()
    {
        var errors = new[]
        {
            TeamErrors.NameTaken("내과", 3), TeamErrors.NotFound(9), TeamErrors.HasStaff(3, "내과", 4), TeamErrors.LastTeam(3, "내과"),
            TeamErrors.RestoreNameTaken(3, "내과", 5, 7, "김수간"),
            TeamErrors.NameTooLong(31, 30), TeamErrors.NameInvalid(), TeamErrors.NameMissing(),
        };

        Assert.All(errors, error => Assert.DoesNotContain(error.Log.Values, v => v.ToString()!.Contains("내과")));
        Assert.Equal(3, TeamErrors.NameTaken("내과", 3).Log["existingTeamId"]);
        Assert.Equal(3, TeamErrors.HasStaff(3, "내과", 4).Log["teamId"]);
        Assert.Equal(4, TeamErrors.HasStaff(3, "내과", 4).Log["staffCount"]);
        Assert.Equal(3, TeamErrors.LastTeam(3, "내과").Log["teamId"]);
        Assert.Equal(5, TeamErrors.RestoreNameTaken(3, "내과", 5, 7, "김수간").Log["existingTeamId"]);
        Assert.Equal(9, TeamErrors.NotFound(9).Log["teamId"]);
    }

    [Fact]
    public void UnknownCode_IsShownWithItsCodeInsteadOfBeingHidden()
    {
        Assert.Equal("알 수 없는 오류입니다. (코드: x.y)", ErrorTexts.Describe(new AppError("x.y")));
    }

    [Fact]
    public void ImportException_CarriesTheErrorAndItsCause()
    {
        var error = FileErrors.ImportNotXlsx(Cause);

        var exception = new NurseScheduler.Services.Excel.RosterImportException(error);

        Assert.Same(error, exception.Error);
        Assert.Same(Cause, exception.InnerException);
    }
}

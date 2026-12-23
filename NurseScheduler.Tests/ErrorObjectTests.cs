using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Services.Errors;
using NurseScheduler.ViewModels.Errors;
using Xunit;

namespace NurseScheduler.Tests;

public class ErrorObjectTests
{
    private const string Kept = " 화면의 스케줄은 그대로 두었습니다.";
    private static readonly Exception Cause = new InvalidOperationException("원본 예외");

    // 코드와 문구 전체. 코드가 바뀌거나 문구가 달라지면 여기서 걸린다.
    public static TheoryData<string, AppError, string> AllErrors() => new()
    {
        { "storage.save-roster-failed", StorageErrors.SaveRosterFailed(2026, 5, StorageErrors.ShownAfterSaveFailure.Nothing, Cause),
            "근무표를 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요. (원인: 원본 예외)" },
        { "storage.save-roster-failed", StorageErrors.SaveRosterFailed(2026, 5, StorageErrors.ShownAfterSaveFailure.PreviousRoster, Cause),
            "근무표를 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요. 이전에 저장된 근무표를 그대로 보여 줍니다. (원인: 원본 예외)" },
        { "storage.save-roster-failed", StorageErrors.SaveRosterFailed(2026, 5, StorageErrors.ShownAfterSaveFailure.Cleared, Cause),
            "근무표를 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요. 저장된 근무표도 읽지 못해 화면을 비웠습니다. (원인: 원본 예외)" },
        { "storage.delete-staff-failed", StorageErrors.DeleteStaffFailed(7, "김수간", Cause),
            "'김수간'을(를) 삭제하지 못했습니다. 아무것도 지우지 않았습니다. (원인: 원본 예외)" },
        { "file.export-empty", FileErrors.ExportEmpty(), "내보낼 스케줄이 없습니다." },
        { "file.export-write-failed", FileErrors.ExportWriteFailed(@"C:\근무표\5월.xlsx", Cause),
            @"스케줄 파일을 저장하지 못했습니다. 다른 프로그램에서 파일을 열어 두었거나 저장 권한이 없는지 확인해 주세요: C:\근무표\5월.xlsx" },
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
        { "file.import-changed-while-reading", FileErrors.ImportChangedWhileReading(),
            "파일을 읽는 동안 달이나 직원이 바뀌었거나 계산이 시작되어 불러오지 않았습니다." + Kept },
        { "file.import-prompt-open", FileErrors.ImportPromptOpen(),
            "다른 질문이 열려 있어 파일을 불러오지 않았습니다. 질문에 답한 뒤 다시 불러와 주세요." },
        { "file.import-changed-while-asking", FileErrors.ImportChangedWhileAsking(),
            "묻는 동안 달이나 직원 정보가 바뀌어 불러오지 않았습니다. 파일을 다시 불러와 주세요." },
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
        var defined = new[] { typeof(StorageErrors), typeof(FileErrors) }
            .SelectMany(t => t.GetFields())
            .Where(f => f.IsLiteral && f.Name.EndsWith("Code"))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.Equal(defined.Count, defined.Distinct().Count());
        Assert.Equal(defined.Order(), AllErrors().Select(row => (string)row[0]).Distinct().Order());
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

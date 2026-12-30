using System;

namespace NurseScheduler.Services.Errors;

/// <summary>엑셀 근무표를 내보내고 불러오다 난 오류의 코드와 값. 문구는 <c>ViewModels/Errors/FileErrorTexts.cs</c>가 만든다. 경로에는 사용자 이름이 들어갈 수 있어 로그용 값에 담지 않는다.</summary>
public static class FileErrors
{
    public const string ExportEmptyCode = "file.export-empty";
    public const string ExportWriteFailedCode = "file.export-write-failed";
    public const string OpenFailedCode = "file.open-failed";
    public const string ImportBusyCode = "file.import-busy";
    public const string ImportNotFoundCode = "file.import-not-found";
    public const string ImportReadFailedCode = "file.import-read-failed";
    public const string ImportNotXlsxCode = "file.import-not-xlsx";
    public const string ImportTooManyRowsCode = "file.import-too-many-rows";
    public const string ImportEmptyCode = "file.import-empty";
    public const string ImportDuplicateDayColumnCode = "file.import-duplicate-day-column";
    public const string ImportNoNameOrIdColumnCode = "file.import-no-name-or-id-column";
    public const string ImportNoDayColumnsCode = "file.import-no-day-columns";
    public const string ImportWrongMonthCode = "file.import-wrong-month";
    public const string ImportNoStaffRowsCode = "file.import-no-staff-rows";
    public const string ImportNoMatchingStaffCode = "file.import-no-matching-staff";
    public const string ImportChangedWhileReadingCode = "file.import-changed-while-reading";
    public const string ImportPromptOpenCode = "file.import-prompt-open";
    public const string ImportChangedWhileAskingCode = "file.import-changed-while-asking";

    public static AppError ExportEmpty() => new(ExportEmptyCode);

    public static AppError ExportWriteFailed(string path, Exception cause) =>
        new(ExportWriteFailedCode, screen: AppError.Values(("path", path)), cause: cause);

    /// <summary>내보낸 파일이나 그 폴더를 운영체제로 열지 못했다. 경로는 로그에 남기지 않는다.</summary>
    public static AppError OpenFailed(string path, Exception cause) =>
        new(OpenFailedCode, screen: AppError.Values(("path", path)), cause: cause);

    public static AppError ImportBusy() => new(ImportBusyCode);

    public static AppError ImportNotFound() => new(ImportNotFoundCode);

    public static AppError ImportReadFailed(string path, Exception cause) =>
        new(ImportReadFailedCode, screen: AppError.Values(("path", path)), cause: cause);

    public static AppError ImportNotXlsx(Exception cause) => new(ImportNotXlsxCode, cause: cause);

    public static AppError ImportTooManyRows(int maxRows) =>
        new(ImportTooManyRowsCode, screen: AppError.Values(("maxRows", maxRows)), log: AppError.Values(("maxRows", maxRows)));

    public static AppError ImportEmpty() => new(ImportEmptyCode);

    public static AppError ImportDuplicateDayColumn(int day) =>
        new(ImportDuplicateDayColumnCode, screen: AppError.Values(("day", day)), log: AppError.Values(("day", day)));

    public static AppError ImportNoNameOrIdColumn() => new(ImportNoNameOrIdColumnCode);

    public static AppError ImportNoDayColumns() => new(ImportNoDayColumnsCode);

    public static AppError ImportWrongMonth(int fileDays, int daysInMonth) =>
        new(ImportWrongMonthCode, screen: AppError.Values(("fileDays", fileDays), ("daysInMonth", daysInMonth)), log: AppError.Values(("fileDays", fileDays), ("daysInMonth", daysInMonth)));

    public static AppError ImportNoStaffRows() => new(ImportNoStaffRowsCode);

    public static AppError ImportNoMatchingStaff(int skippedRows) =>
        new(ImportNoMatchingStaffCode, screen: AppError.Values(("skippedRows", skippedRows)), log: AppError.Values(("skippedRows", skippedRows)));

    public static AppError ImportChangedWhileReading() => new(ImportChangedWhileReadingCode);

    public static AppError ImportPromptOpen() => new(ImportPromptOpenCode);

    /// <param name="changed">묻는 동안 바뀐 입력(직원 정보, 팀, 희망 휴무). 문구가 바뀐 것을 그대로 짚는다.</param>
    public static AppError ImportChangedWhileAsking(GenerationErrors.ChangedInput changed) =>
        new(ImportChangedWhileAskingCode,
            screen: AppError.Values(("changed", changed)),
            log: AppError.Values(("changed", changed.ToString())));
}

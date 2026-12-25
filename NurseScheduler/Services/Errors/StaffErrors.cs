using System;

namespace NurseScheduler.Services.Errors;

/// <summary>직원을 등록하고 고치다 난 오류의 코드와 값. 문구는 <c>ViewModels/Errors/StaffErrorTexts.cs</c>가 만든다.</summary>
public static class StaffErrors
{
    public const string NameMissingCode = "staff.name-missing";
    public const string MaxConsecutiveDaysOutOfRangeCode = "staff.max-consecutive-days-out-of-range";
    public const string NotFoundCode = "staff.not-found";
    public const string LastWorkMonthInvalidCode = "staff.last-work-month-invalid";
    public const string DeleteActiveCode = "staff.delete-active";
    public const string SaveFailedCode = "staff.save-failed";

    public static AppError NameMissing() => new(NameMissingCode);

    public static AppError MaxConsecutiveDaysOutOfRange(int entered, int limit) =>
        new(MaxConsecutiveDaysOutOfRangeCode,
            screen: AppError.Values(("limit", limit)),
            log: AppError.Values(("entered", entered), ("limit", limit)));

    /// <summary>다른 곳에서 이미 지워져 직원을 찾을 수 없다.</summary>
    public static AppError NotFound(uint staffId) =>
        new(NotFoundCode, log: AppError.Values(("staffId", staffId)));

    /// <summary>마지막 근무 달로 정할 수 없는 달(1~9999년, 1~12월 밖)이다.</summary>
    public static AppError LastWorkMonthInvalid(uint staffId, int year, int month) =>
        new(LastWorkMonthInvalidCode,
            screen: AppError.Values(("year", year), ("month", month)),
            log: AppError.Values(("staffId", staffId), ("year", year), ("month", month)));

    /// <summary>재직 중인 직원은 바로 지울 수 없다. 퇴사 처리한 뒤에만 지울 수 있다.</summary>
    public static AppError DeleteActive(uint staffId, string staffName) =>
        new(DeleteActiveCode,
            screen: AppError.Values(("staffName", staffName)),
            log: AppError.Values(("staffId", staffId)));

    /// <summary>저장소가 직원 등록, 수정, 퇴사 처리, 되돌리기를 거부했다. 아무것도 바뀌지 않았다.</summary>
    public static AppError SaveFailed(Exception cause) =>
        new(SaveFailedCode, cause: cause);
}

namespace NurseScheduler.Services.Errors;

/// <summary>직원을 등록하고 고치다 난 오류의 코드와 값. 문구는 <c>ViewModels/Errors/StaffErrorTexts.cs</c>가 만든다.</summary>
public static class StaffErrors
{
    public const string NameMissingCode = "staff.name-missing";
    public const string MaxConsecutiveDaysOutOfRangeCode = "staff.max-consecutive-days-out-of-range";

    public static AppError NameMissing() => new(NameMissingCode);

    public static AppError MaxConsecutiveDaysOutOfRange(int entered, int limit) =>
        new(MaxConsecutiveDaysOutOfRangeCode,
            screen: AppError.Values(("limit", limit)),
            log: AppError.Values(("entered", entered), ("limit", limit)));
}

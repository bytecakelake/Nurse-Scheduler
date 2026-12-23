using NurseScheduler.Services.Errors;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>직원 등록 오류의 문구. 코드와 값은 <see cref="StaffErrors"/>가 정한다.</summary>
public static class StaffErrorTexts
{
    public static string? Describe(AppError error) => error.Code switch
    {
        StaffErrors.NameMissingCode => "간호사 이름을 입력해 주세요.",
        StaffErrors.MaxConsecutiveDaysOutOfRangeCode => $"최대 연속 근무일은 1~{error.Screen["limit"]}일 사이여야 합니다.",
        _ => null,
    };
}

using NurseScheduler.Services.Errors;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>직원 등록 오류의 문구. 코드와 값은 <see cref="StaffErrors"/>가 정한다.</summary>
public static class StaffErrorTexts
{
    public static string? Describe(AppError error) => error.Code switch
    {
        StaffErrors.NameMissingCode => "간호사 이름을 입력해 주세요.",
        StaffErrors.MaxConsecutiveDaysOutOfRangeCode => $"최대 연속 근무일은 1~{error.Screen["limit"]}일 사이여야 합니다.",
        StaffErrors.NotFoundCode => "간호사를 찾을 수 없습니다. 다른 곳에서 삭제되었는지 확인해 주세요.",
        StaffErrors.LastWorkMonthInvalidCode => $"{error.Screen["year"]}년 {error.Screen["month"]}월은 마지막 근무 달로 정할 수 없습니다. 1~9999년의 1~12월 중에서 골라 주세요.",
        StaffErrors.DeleteActiveCode => $"'{error.Screen["staffName"]}'은(는) 재직 중이라 삭제할 수 없습니다. 먼저 퇴사 처리한 뒤에 삭제해 주세요.",
        StaffErrors.SaveFailedCode => $"직원 정보를 저장하지 못했습니다. 아무것도 바꾸지 않았습니다. 저장 공간과 파일 권한을 확인하고 다른 프로그램이 데이터를 쓰고 있지 않은지 본 뒤 다시 저장해 주세요. (원인: {error.Cause?.Message})",
        _ => null,
    };
}

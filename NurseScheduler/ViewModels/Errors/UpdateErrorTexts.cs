using NurseScheduler.Services.Errors;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>업데이트 확인 오류의 문구. 코드와 값은 <see cref="UpdateErrors"/>가 정한다.</summary>
public static class UpdateErrorTexts
{
    public static string? Describe(AppError error) => error.Code switch
    {
        UpdateErrors.CheckFailedCode =>
            $"새 버전을 확인하지 못했습니다. 인터넷 연결을 확인한 뒤 다시 시도해 주세요. (원인: {error.Cause?.Message})",
        _ => null,
    };
}

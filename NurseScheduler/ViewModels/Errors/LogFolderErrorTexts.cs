using NurseScheduler.Services.Errors;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>로그 폴더 오류의 문구. 코드와 값은 <see cref="LogFolderErrors"/>가 정한다.</summary>
public static class LogFolderErrorTexts
{
    public static string? Describe(AppError error) => error.Code switch
    {
        LogFolderErrors.OpenFailedCode =>
            $"로그 폴더를 열지 못했습니다. 파일 관리 프로그램에서 직접 열어 주세요: {error.Screen["folder"]} (원인: {error.Cause?.Message})",
        _ => null,
    };
}

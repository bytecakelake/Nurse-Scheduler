using NurseScheduler.Services.Errors;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>오류를 화면에 보일 문장으로 바꾼다. 문구는 기능별 파일이 갖고, 여기서는 코드로 어느 파일인지만 가른다.</summary>
public static class ErrorTexts
{
    public static string Describe(AppError error) =>
        StorageErrorTexts.Describe(error)
        ?? FileErrorTexts.Describe(error)
        ?? GenerationErrorTexts.Describe(error)
        ?? SettingsErrorTexts.Describe(error)
        ?? StaffErrorTexts.Describe(error)
        ?? TeamErrorTexts.Describe(error)
        ?? UpdateErrorTexts.Describe(error)
        ?? LogFolderErrorTexts.Describe(error)
        ?? $"알 수 없는 오류입니다. (코드: {error.Code})";
}

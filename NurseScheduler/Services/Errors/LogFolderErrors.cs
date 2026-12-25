using System;

namespace NurseScheduler.Services.Errors;

/// <summary>로그 폴더를 만들거나 열다 난 오류의 코드와 값. 문구는 <c>ViewModels/Errors/LogFolderErrorTexts.cs</c>가 만든다. 폴더 경로는 화면에만 보이고 로그에는 남기지 않는다.</summary>
public static class LogFolderErrors
{
    public const string OpenFailedCode = "log-folder.open-failed";

    public static AppError OpenFailed(string folder, Exception cause) =>
        new(OpenFailedCode, screen: AppError.Values(("folder", folder)), cause: cause);
}

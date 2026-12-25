using System;
using System.Collections.Generic;

namespace NurseScheduler.Services.Errors;

/// <summary>앱 설정을 저장하다 난 오류의 코드와 값. 문구는 <c>ViewModels/Errors/SettingsErrorTexts.cs</c>가 만든다. 설정 이름은 고정 문자열이라 로그에 남겨도 된다.</summary>
public static class SettingsErrors
{
    public const string SaveFailedCode = "settings.save-failed";
    public const string InvalidValueCode = "settings.invalid-value";

    public static AppError SaveFailed(string name, Exception cause) =>
        new(SaveFailedCode,
            screen: AppError.Values(("name", name)),
            log: AppError.Values(("name", name)),
            cause: cause);

    /// <summary>범위를 벗어난 값이라 저장하지 않았다. <paramref name="issues"/>는 <c>CpSatSolverSettings.Validate</c>가 만든 이유다.</summary>
    public static AppError InvalidValue(string name, IReadOnlyList<string> issues) =>
        new(InvalidValueCode,
            screen: AppError.Values(("name", name), ("issues", string.Join(" ", issues))),
            log: AppError.Values(("name", name), ("issueCount", issues.Count)));
}

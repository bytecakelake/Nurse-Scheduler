using System;

namespace NurseScheduler.Services.Errors;

/// <summary>새 버전을 직접 확인하다 난 오류의 코드와 값. 문구는 <c>ViewModels/Errors/UpdateErrorTexts.cs</c>가 만든다.</summary>
public static class UpdateErrors
{
    public const string CheckFailedCode = "update.check-failed";

    public static AppError CheckFailed(Exception cause) => new(CheckFailedCode, cause: cause);
}

using System;
using NurseScheduler.Services.Errors;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>저장 오류의 문구. 코드와 값은 <see cref="StorageErrors"/>가 정한다.</summary>
public static class StorageErrorTexts
{
    public static string? Describe(AppError error) => error.Code switch
    {
        StorageErrors.SaveRosterFailedCode =>
            $"근무표를 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요.{Shown((StorageErrors.ShownAfterSaveFailure)error.Screen["shown"])} (원인: {error.Cause?.Message})",
        StorageErrors.RosterChangedCode =>
            $"다른 곳에서 {error.Screen["year"]}년 {error.Screen["month"]}월 근무표가 바뀌어 저장하지 않았습니다. 현재 근무표를 확인한 뒤 다시 시도해 주세요.",
        StorageErrors.ReadRosterFailedCode =>
            $"{error.Screen["year"]}년 {error.Screen["month"]}월 {ReadFailed((StorageErrors.ReadFailedWhile)error.Screen["during"])} (원인: {error.Cause?.Message})",
        StorageErrors.ReadWantedOffsFailedCode =>
            $"{error.Screen["year"]}년 {error.Screen["month"]}월 희망 휴무를 읽지 못했습니다. 아무것도 바꾸지 않았습니다. 잠시 뒤 다른 달로 갔다가 다시 열어 주세요. (원인: {error.Cause?.Message})",
        StorageErrors.SavedButNotShownCode =>
            $"{error.Screen["saved"]}. 다만 화면에 보이지 못했습니다. 다른 달로 갔다가 다시 열어 주세요. (원인: {error.Cause?.Message})",
        StorageErrors.DeleteStaffFailedCode =>
            $"'{error.Screen["staffName"]}'을(를) 삭제하지 못했습니다. 아무것도 지우지 않았습니다. (원인: {error.Cause?.Message})",
        StorageErrors.SaveWantedOffFailedCode =>
            $"'{error.Screen["staffName"]}'의 {error.Screen["month"]}월 {error.Screen["day"]}일 희망 휴무를 저장하지 못했습니다. 칸은 저장된 값 그대로입니다. (원인: {error.Cause?.Message})",
        _ => null,
    };

    private static string ReadFailed(StorageErrors.ReadFailedWhile during) => during switch
    {
        StorageErrors.ReadFailedWhile.StartingGeneration => "근무표를 읽지 못해 생성하기를 시작하지 않았습니다. 아무것도 바꾸지 않았습니다. 잠시 뒤 다시 시도해 주세요.",
        StorageErrors.ReadFailedWhile.CheckingResult => "근무표를 확인할 내용을 읽지 못해 만든 근무표를 저장하지 않았습니다. 아무것도 바꾸지 않았습니다. 잠시 뒤 다시 만들어 주세요.",
        StorageErrors.ReadFailedWhile.Importing => "근무표를 확인할 내용을 읽지 못해 파일을 불러오지 않았습니다. 아무것도 바꾸지 않았습니다. 잠시 뒤 다시 불러와 주세요.",
        _ => "근무표를 읽지 못했습니다. 아무것도 바꾸지 않았습니다. 잠시 뒤 다른 달로 갔다가 다시 열어 주세요.",
    };

    private static string Shown(StorageErrors.ShownAfterSaveFailure shown) => shown switch
    {
        StorageErrors.ShownAfterSaveFailure.PreviousRoster => " 이전에 저장된 근무표를 그대로 보여 줍니다.",
        StorageErrors.ShownAfterSaveFailure.Cleared => " 저장된 근무표도 읽지 못해 화면을 비웠습니다.",
        _ => string.Empty,
    };
}

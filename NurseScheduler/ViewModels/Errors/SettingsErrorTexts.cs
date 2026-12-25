using NurseScheduler.Models;
using NurseScheduler.Services.Errors;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>설정 오류의 문구. 코드와 값은 <see cref="SettingsErrors"/>가 정한다.</summary>
public static class SettingsErrorTexts
{
    public static string? Describe(AppError error) => error.Code switch
    {
        SettingsErrors.SaveFailedCode =>
            $"{Label(error)} 설정을 저장하지 못했습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 시도해 주세요. 화면의 값은 바꾸지 않았습니다. (원인: {error.Cause?.Message})",
        SettingsErrors.InvalidValueCode =>
            $"{Label(error)} 설정을 저장하지 않았습니다. {error.Screen["issues"]}",
        _ => null,
    };

    private static string Label(AppError error) => (string)error.Screen["name"] switch
    {
        AppSettings.TableDensityName => "표 밀도",
        AppSettings.DefaultFairnessName => "공정성 수준 기본값",
        AppSettings.WorkersName => "CPU 코어",
        AppSettings.FixedSeedName => "난수 시드",
        AppSettings.FairnessBudgetName => "계산량",
        AppSettings.GenerationGroupName => "근무표 만들기",
        AppSettings.ShiftColorsName => "근무 색상",
        _ => "이",
    };
}

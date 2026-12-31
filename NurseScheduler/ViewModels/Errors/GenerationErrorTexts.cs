using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Services.Errors;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>근무표 만들기 오류의 문구. 코드와 값은 <see cref="GenerationErrors"/>가 정한다.</summary>
public static class GenerationErrorTexts
{
    public static string? Describe(AppError error) => error.Code switch
    {
        GenerationErrors.InvalidSettingsCode => "근무표 만들기 설정이 올바르지 않습니다.",
        GenerationErrors.ModelFailedCode => $"근무표 모델을 만들지 못했습니다(솔버 상태: {error.Screen["solverStatus"]}). 개발자에게 알려 주세요.",
        GenerationErrors.RuleCheckFailedCode => "근무표를 만들었지만 규칙 검사에서 위반이 나와 쓰지 않았습니다. 프로그램 오류이니 개발자에게 알려 주세요.",
        GenerationErrors.ResultBreaksRulesCode =>
            $"만든 근무표가 근무 규칙을 {error.Screen["count"]}건 어겨 저장하지 않았습니다.{((bool)error.Screen["savedRosterKept"] ? " 저장된 근무표는 그대로입니다." : string.Empty)} {error.Screen["firstMessage"]}",
        GenerationErrors.SolverFailedCode =>
            $"근무표를 만드는 중 프로그램 오류가 나서 만들지 못했습니다.{((bool)error.Screen["savedRosterKept"] ? " 저장된 근무표는 그대로입니다." : string.Empty)} 다시 만들어 보고, 같은 오류가 나면 진단 로그를 개발자에게 보내 주세요. 설정의 프로그램 정보에서 '로그 폴더 열기'를 누르면 로그가 있는 폴더가 열립니다.",
        GenerationErrors.TooFewStaffCode => $"최소 {error.Screen["required"]}명 이상의 간호사가 필요합니다.",
        GenerationErrors.InputChangedWhileAskingCode =>
            (bool)error.Screen["teamsChanged"]
                ? "묻는 동안 달이나 직원 정보, 팀이 바뀌어 만들지 않았습니다. 다시 만들어 주세요."
                : "묻는 동안 달이나 직원 정보가 바뀌어 만들지 않았습니다. 다시 만들어 주세요.",
        GenerationErrors.InputChangedWhileCalculatingCode => ChangedWhileCalculating(error),
        _ => null,
    };

    private static string ChangedWhileCalculating(AppError error)
    {
        var changed = (GenerationErrors.ChangedInput)error.Screen["changed"];
        var names = new List<(string Name, string Josa)>();
        if (changed.HasFlag(GenerationErrors.ChangedInput.Staff))
        {
            names.Add(("직원 정보", "가"));
        }

        if (changed.HasFlag(GenerationErrors.ChangedInput.Teams))
        {
            names.Add(("팀", "이"));
        }

        if (changed.HasFlag(GenerationErrors.ChangedInput.WantedOffs))
        {
            names.Add(("희망 휴무", "가"));
        }

        if (changed.HasFlag(GenerationErrors.ChangedInput.NextMonthWantedOffs))
        {
            names.Add(("다음 달 희망 휴무", "가"));
        }

        if (changed.HasFlag(GenerationErrors.ChangedInput.NightDelegates))
        {
            names.Add(("추가 밤 근무자 선택", "이"));
        }

        if (changed.HasFlag(GenerationErrors.ChangedInput.Carryover))
        {
            names.Add(("전월 말 근무", "가"));
        }

        string kept = (bool)error.Screen["savedRosterKept"] ? " 저장된 근무표를 그대로 보여 줍니다." : string.Empty;
        return $"스케줄을 계산하는 동안 {string.Join(", ", names.Select(n => n.Name))}{names[^1].Josa} 바뀌어 결과를 쓰지 않았습니다.{kept} 다시 만들어 주세요.";
    }
}

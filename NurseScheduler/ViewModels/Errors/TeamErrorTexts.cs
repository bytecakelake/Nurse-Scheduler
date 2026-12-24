using NurseScheduler.Services.Errors;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>팀 오류의 문구. 코드와 값은 <see cref="TeamErrors"/>가 정한다.</summary>
public static class TeamErrorTexts
{
    public static string? Describe(AppError error) => error.Code switch
    {
        TeamErrors.NameMissingCode => "팀 이름을 입력해 주세요.",
        TeamErrors.NameTooLongCode => $"팀 이름은 {error.Screen["limit"]}자 이하여야 합니다.",
        TeamErrors.NameInvalidCode => "팀 이름에는 줄바꿈 같은 제어 문자를 쓸 수 없습니다.",
        TeamErrors.NameTakenCode => $"'{error.Screen["name"]}' 팀이 이미 있습니다. 다른 이름을 입력해 주세요.",
        TeamErrors.NotFoundCode => "팀을 찾을 수 없습니다. 다른 곳에서 지워졌는지 확인해 주세요.",
        TeamErrors.HasStaffCode =>
            $"'{error.Screen["teamName"]}'에 간호사 {error.Screen["staffCount"]}명이 있어 삭제할 수 없습니다. 간호사를 다른 팀으로 옮긴 뒤 삭제해 주세요.",
        TeamErrors.LastTeamCode => $"'{error.Screen["teamName"]}'은(는) 마지막 팀이라 삭제할 수 없습니다. 근무표에는 팀이 하나 이상 있어야 합니다.",
        _ => null,
    };
}

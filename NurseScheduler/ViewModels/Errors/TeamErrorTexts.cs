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
        TeamErrors.NameTakenCode => $"같은 이름의 팀이 이미 있습니다: {error.Screen["name"]}",
        TeamErrors.NotFoundCode => "팀을 찾을 수 없습니다. 다른 곳에서 지워졌는지 확인해 주세요.",
        TeamErrors.HasStaffCode =>
            $"'{error.Screen["teamName"]}'에 재직 중인 간호사 {error.Screen["staffCount"]}명이 있어 삭제할 수 없습니다. 간호사를 퇴사 처리하거나 다른 팀으로 옮긴 뒤 삭제해 주세요.",
        TeamErrors.LastTeamCode => $"마지막 남은 팀('{error.Screen["teamName"]}')은 삭제할 수 없습니다. 근무표에는 팀이 하나 이상 있어야 합니다.",
        TeamErrors.RestoreNameTakenCode =>
            $"'{error.Screen["staffName"]}'을(를) 되돌릴 수 없습니다. 삭제한 팀의 이름('{error.Screen["teamName"]}')을 다른 팀이 쓰고 있습니다. 그 팀의 이름을 바꾼 뒤 다시 되돌려 주세요.",
        TeamErrors.SaveFailedCode => $"팀을 저장하지 못했습니다. 아무것도 바꾸지 않았습니다. 저장 공간과 파일 권한을 확인한 뒤 다시 저장해 주세요. (원인: {error.Cause?.Message})",
        _ => null,
    };
}

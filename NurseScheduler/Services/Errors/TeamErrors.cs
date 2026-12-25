using System;

namespace NurseScheduler.Services.Errors;

/// <summary>팀을 만들고 고치고 지우다 난 오류의 코드와 값. 문구는 <c>ViewModels/Errors/TeamErrorTexts.cs</c>가 만든다. 로그용 값에는 팀 이름 대신 번호만 담는다.</summary>
public static class TeamErrors
{
    public const string NameMissingCode = "team.name-missing";
    public const string NameTooLongCode = "team.name-too-long";
    public const string NameInvalidCode = "team.name-invalid";
    public const string NameTakenCode = "team.name-taken";
    public const string NotFoundCode = "team.not-found";
    public const string HasStaffCode = "team.has-staff";
    public const string LastTeamCode = "team.last-team";
    public const string RestoreNameTakenCode = "team.restore-name-taken";
    public const string SaveFailedCode = "team.save-failed";

    public static AppError NameMissing() => new(NameMissingCode);

    public static AppError NameTooLong(int length, int limit) =>
        new(NameTooLongCode,
            screen: AppError.Values(("limit", limit)),
            log: AppError.Values(("length", length), ("limit", limit)));

    /// <summary>줄바꿈이나 제어 문자처럼 엑셀 칸과 목록에 그대로 둘 수 없는 글자가 들어 있다.</summary>
    public static AppError NameInvalid() => new(NameInvalidCode);

    /// <summary>같은 이름의 팀이 이미 있다(앞뒤 공백과 대소문자는 무시한다).</summary>
    public static AppError NameTaken(string name, int existingTeamId) =>
        new(NameTakenCode,
            screen: AppError.Values(("name", name)),
            log: AppError.Values(("existingTeamId", existingTeamId)));

    public static AppError NotFound(int teamId) =>
        new(NotFoundCode, log: AppError.Values(("teamId", teamId)));

    /// <summary>재직 중인 직원이 남은 팀은 지울 수 없다. 직원을 퇴사 처리하거나 다른 팀으로 옮긴 뒤에 지워야 한다.</summary>
    public static AppError HasStaff(int teamId, string teamName, int staffCount) =>
        new(HasStaffCode,
            screen: AppError.Values(("teamName", teamName), ("staffCount", staffCount)),
            log: AppError.Values(("teamId", teamId), ("staffCount", staffCount)));

    /// <summary>팀이 하나도 없으면 근무표를 만들 수 없으므로 마지막 팀은 지울 수 없다.</summary>
    public static AppError LastTeam(int teamId, string teamName) =>
        new(LastTeamCode,
            screen: AppError.Values(("teamName", teamName)),
            log: AppError.Values(("teamId", teamId)));

    /// <summary>지운 팀의 직원을 되돌리려는데 그동안 다른 팀이 같은 이름을 가졌다. 다른 팀의 이름을 바꾼 뒤에 되돌려야 한다.</summary>
    public static AppError RestoreNameTaken(int teamId, string teamName, int existingTeamId, uint staffId, string staffName) =>
        new(RestoreNameTakenCode,
            screen: AppError.Values(("teamName", teamName), ("staffName", staffName)),
            log: AppError.Values(("teamId", teamId), ("existingTeamId", existingTeamId), ("staffId", staffId)));

    /// <summary>저장소가 팀 변경을 거부했다. 한 트랜잭션이므로 아무것도 바뀌지 않았다.</summary>
    public static AppError SaveFailed(Exception cause) =>
        new(SaveFailedCode, cause: cause);
}

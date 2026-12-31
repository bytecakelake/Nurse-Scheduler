using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Errors;

/// <summary>
/// 근무표 만들기가 실패한 오류의 코드와 값. 문구는 <c>ViewModels/Errors/GenerationErrorTexts.cs</c>가 만든다.
/// "모든 규칙을 지키는 근무표가 없음", 사전 점검 실패, 부딪히는 조건 목록, 사용자가 멈춤은 오류가 아니라 결과이므로 여기에 두지 않는다.
/// </summary>
public static class GenerationErrors
{
    public const string InvalidSettingsCode = "generation.invalid-settings";
    public const string ModelFailedCode = "generation.model-failed";
    public const string RuleCheckFailedCode = "generation.rule-check-failed";
    public const string ResultBreaksRulesCode = "generation.result-breaks-rules";
    public const string SolverFailedCode = "generation.solver-failed";
    public const string TooFewStaffCode = "generation.too-few-staff";
    public const string InputChangedWhileAskingCode = "generation.input-changed-while-asking";
    public const string InputChangedWhileCalculatingCode = "generation.input-changed-while-calculating";

    /// <summary>근무표를 계산하는 동안 바뀐 입력. 문구의 나열 순서는 이 enum의 순서와 다르다. 직원 정보, 팀, 희망 휴무, 다음 달 희망 휴무, 추가 밤 근무자 선택, 전월 말 근무 순이며 <c>ViewModels/Errors/GenerationErrorTexts.cs</c>가 정한다.</summary>
    [Flags]
    public enum ChangedInput
    {
        Staff = 1,
        WantedOffs = 2,
        NightDelegates = 4,
        Teams = 8,
        Carryover = 16,
        NextMonthWantedOffs = 32,
    }

    /// <summary>솔버를 부르기 전에 만들기 설정의 범위를 확인해 막았다. 어느 설정이 틀렸는지는 원인 목록에 따로 담긴다.</summary>
    public static AppError InvalidSettings(int issueCount) =>
        new(InvalidSettingsCode, log: AppError.Values(("issueCount", issueCount)));

    /// <summary>솔버가 풀이 결과로 근무표도 불가능 판정도 내지 못한 상태(모델 결함). <paramref name="phase"/>는 첫 근무표 단계인지 공정성 단계인지다.</summary>
    public static AppError ModelFailed(string solverStatus, string phase, int year, int month) =>
        new(ModelFailedCode,
            screen: AppError.Values(("solverStatus", solverStatus)),
            log: AppError.Values(("solverStatus", solverStatus), ("phase", phase), ("year", year), ("month", month)));

    /// <summary>엔진이 만든 근무표를 규칙 검사기가 거부했다. 프로그램 오류이므로 위반한 직원의 ID와 규칙만 로그에 남긴다.</summary>
    public static AppError RuleCheckFailed(IReadOnlyList<ValidationWarning> violations, int year, int month) =>
        new(RuleCheckFailedCode, log: ViolationLog(violations, year, month));

    /// <summary>화면에 채운 근무표가 하드 제약을 어겨 저장하지 않았다. <paramref name="savedRosterKept"/>는 저장된 근무표가 화면에 남았는지다.</summary>
    public static AppError ResultBreaksRules(IReadOnlyList<ValidationWarning> violations, int year, int month, bool savedRosterKept) =>
        new(ResultBreaksRulesCode,
            screen: AppError.Values(("count", violations.Count), ("firstMessage", violations[0].Message), ("savedRosterKept", savedRosterKept)),
            log: ViolationLog(violations, year, month));

    /// <summary>솔버를 부르다 예외가 났다(예: 네이티브 라이브러리를 읽지 못함). 원본 예외는 <c>Cause</c>에 담는다. <paramref name="savedRosterKept"/>는 저장된 근무표가 화면에 남았는지다.</summary>
    public static AppError SolverFailed(int year, int month, bool savedRosterKept, Exception cause) =>
        new(SolverFailedCode,
            screen: AppError.Values(("savedRosterKept", savedRosterKept)),
            log: AppError.Values(("year", year), ("month", month)),
            cause: cause);

    public static AppError TooFewStaff(int staffCount, int required) =>
        new(TooFewStaffCode,
            screen: AppError.Values(("required", required)),
            log: AppError.Values(("staffCount", staffCount), ("required", required)));

    /// <param name="teamsChanged">팀이 늘거나 줄었다.</param>
    public static AppError InputChangedWhileAsking(bool teamsChanged = false) =>
        new(InputChangedWhileAskingCode,
            screen: AppError.Values(("teamsChanged", teamsChanged)),
            log: AppError.Values(("teamsChanged", teamsChanged)));

    public static AppError InputChangedWhileCalculating(ChangedInput changed, bool savedRosterKept) =>
        new(InputChangedWhileCalculatingCode,
            screen: AppError.Values(("changed", changed), ("savedRosterKept", savedRosterKept)),
            log: AppError.Values(("changed", changed.ToString())));

    // 이름과 메시지는 담지 않는다. 직원은 ID, 규칙은 고정된 규칙 이름이다.
    private static IReadOnlyDictionary<string, object> ViolationLog(IReadOnlyList<ValidationWarning> violations, int year, int month) =>
        AppError.Values(
            ("year", year),
            ("month", month),
            ("count", violations.Count),
            ("rules", string.Join(",", violations.Select(v => v.RuleName).Distinct().Order(StringComparer.Ordinal))),
            ("staffIds", string.Join(",", violations.Where(v => v.StaffMemberId is not null).Select(v => v.StaffMemberId!.Value).Distinct().Order())));
}

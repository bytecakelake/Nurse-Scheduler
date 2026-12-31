using System.Collections.Generic;

namespace NurseScheduler.Services.Scheduler;

/// <summary>
/// 사전 점검 결과 하나. <see cref="Text"/>는 사람이 읽는 문장이고, <see cref="Advice"/>는 그 문장의 계산에서 바로 얻은 고칠 방법이다.
/// 안전하게 계산할 수 없는 고칠 방법은 넣지 않는다(조언이 비어 있을 수 있다).
/// </summary>
public sealed record PreValidateIssue(string Text, List<PreValidateAdvice> Advice);

/// <summary>
/// 사전 점검 결과에 딸린 고칠 방법 하나. <see cref="Kind"/>는 조언의 종류(<see cref="PreValidateAdviceKind"/>의 상수),
/// <see cref="Target"/>은 조언이 가리키는 팀 또는 직원의 번호(없으면 null), <see cref="Amount"/>는 조언의 양이다.
/// <see cref="Amount"/>의 뜻은 <see cref="Kind"/>가 정하고(옮길 직원 수, 지울 희망 휴무 일 수 따위), 수치가 없는 조언은 0이다.
/// </summary>
public sealed record PreValidateAdvice(string Text, string Kind, int? Target, int Amount);

/// <summary>고칠 방법의 종류. <see cref="PreValidateAdvice.Target"/>과 <see cref="PreValidateAdvice.Amount"/>의 뜻은 종류마다 아래에 적었다.</summary>
public static class PreValidateAdviceKind
{
    /// <summary>팀에 간호사를 더 둔다(다른 팀에서 옮기거나 새로 등록). Target은 팀, Amount는 더 둘 직원 수다.</summary>
    public const string TeamMembers = "team-members";

    /// <summary>직원을 더 등록한다. Target은 null, Amount는 더 등록할 직원 수다.</summary>
    public const string AddStaff = "add-staff";

    /// <summary>추가 밤 근무자를 더 고른다. Target은 팀, Amount는 더 고를 직원 수다.</summary>
    public const string SelectDelegate = "select-delegate";

    /// <summary>직원 화면에서 근속 월수를 입력한다. Target은 직원, Amount는 0이다.</summary>
    public const string EnterTenure = "enter-tenure";

    /// <summary>희망 휴무를 지우거나 옮긴다. Target은 팀(그 날짜에 겹친 경우) 또는 직원, Amount는 지울 희망 휴무 수다.</summary>
    public const string ReduceWanted = "reduce-wanted";

    /// <summary>최대 연속 근무일을 늘린다. 리더의 연속 근무일이면 Target은 직원, 팀의 근무 인원 부족이면 Target은 팀이며, Amount는 올릴 최대 연속 근무일이다.</summary>
    public const string RaiseMaxConsecutive = "raise-max-consecutive";

    /// <summary>리더를 다른 팀으로 옮기거나 역할을 바꿔 줄인다. Target은 팀, Amount는 줄일 리더 수다.</summary>
    public const string RemoveLeader = "remove-leader";

    /// <summary>휴무 기준 완화를 켠다. Target은 null, Amount는 필요한 휴무 줄이기 한도(일)이며 M 없애기만으로 되면 0이다.</summary>
    public const string EnableRelaxation = "enable-relaxation";

    /// <summary>설정의 휴무 줄이기 한도를 늘린다. Target은 null, Amount는 필요한 한도(일)다.</summary>
    public const string RaiseOffLimit = "raise-off-limit";
}

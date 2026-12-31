using System.Linq;
using System.Text.RegularExpressions;
using NurseScheduler.Services.Scheduler;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 사전 점검이 알려 주는 문장("[팀 이름 인력 부족] 설명...")을 확인 항목으로 바꾼다. 어떤 입력이 막는지는 사전 점검이 정하고,
/// 여기서는 제목의 말로 고칠 곳으로 가는 버튼만 고른다. 추가 밤 근무자는 같은 대화상자 아래에서 고르므로 버튼이 없다.
/// </summary>
public static partial class PreCheckIssue
{
    [GeneratedRegex(@"^\[(?<title>[^\]]+)\]\s*(?<detail>.*)$", RegexOptions.Singleline)]
    private static partial Regex Pattern();

    public static GenerationCheck Describe(string issue)
    {
        var match = Pattern().Match(issue);
        string title = match.Success ? match.Groups["title"].Value : "확인 필요";
        string detail = match.Success ? match.Groups["detail"].Value : issue;
        if (title.Contains("희망 휴무"))
        {
            return new GenerationCheck(GenerationCheckKind.Blocking, title, detail, GenerateChoice.GoWantedOff, "희망 휴무로");
        }

        if (title.Contains("추가 밤 근무자"))
        {
            return new GenerationCheck(GenerationCheckKind.Blocking, title, detail, null, null);
        }

        return new GenerationCheck(GenerationCheckKind.Blocking, title, detail, GenerateChoice.GoStaff, "직원으로");
    }

    /// <summary>
    /// 구조화된 사전 점검 결과를 확인 항목으로 바꾼다. 권고(<see cref="PreValidateAdvice"/>)는 확인 항목의 <see cref="GenerationCheck.Advice"/> 줄로 담고,
    /// 버튼은 권고의 고칠 곳으로 직접 고른다(권고가 가리키는 곳이 있으면 문장 제목보다 우선). 권고가 없으면 기존 문장으로 고르는 방식을 그대로 쓴다.
    /// </summary>
    public static GenerationCheck Describe(PreValidateIssue issue)
    {
        var check = Describe(issue.Text);
        if (issue.Advice.Count == 0)
        {
            return check;
        }

        var routed = issue.Advice.Select(a => (Advice: a, Fix: ChoiceFor(a.Kind))).FirstOrDefault(x => x.Fix is { });
        var advice = issue.Advice.Select(a => a.Text).ToList();
        return routed.Fix is { } fix
            ? check with { Fix = fix.Choice, FixLabel = fix.Label, Advice = advice }
            : check with { Advice = advice };
    }

    private static (GenerateChoice Choice, string Label)? ChoiceFor(string kind) => kind switch
    {
        // 직원 화면에서 고치는 것: 팀 인원을 늘리고, 근속 월수와 연속 근무일을 바꾸고, 리더를 줄인다.
        PreValidateAdviceKind.TeamMembers or PreValidateAdviceKind.AddStaff or PreValidateAdviceKind.EnterTenure or
        PreValidateAdviceKind.RaiseMaxConsecutive or PreValidateAdviceKind.RemoveLeader => (GenerateChoice.GoStaff, "직원으로"),
        PreValidateAdviceKind.ReduceWanted => (GenerateChoice.GoWantedOff, "희망 휴무로"),
        // 추가 밤 근무자 선택과 휴무 기준 완화는 같은 대화상자에서, 휴무 줄이기 한도는 설정 화면에서 고치므로 버튼이 없다.
        _ => null,
    };
}

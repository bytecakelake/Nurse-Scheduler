using System.Collections.Generic;

namespace NurseScheduler.Services.Scheduler;

/// <summary>
/// 사전 점검 결과를 CLI가 볼 수 있게 줄로 바꾼다. 권고는 문장을 읽지 않고 구조화된 값(<see cref="PreValidateIssue"/>,
/// <see cref="PreValidateAdvice"/>)을 그대로 보인다. 대화상자의 권고 표시와 버튼 고르기는 <c>PreCheckIssue</c>가 한다.
/// </summary>
public static class PreCheckTexts
{
    /// <summary>
    /// 권고가 꼭 답이 아님을 알리는 주의 문장. 대화상자와 CLI가 권고를 보일 때 함께 보인다.
    /// 권고는 필요조건을 채우는 방법을 알릴 뿐, 이렇게 고쳐도 근무표를 만들 수 있다고 보장하지 않는다.
    /// </summary>
    public const string AdviceDisclaimer = "※ 권고는 참고일 뿐, 이렇게 고쳐도 근무표를 만들 수 있다고 보장하지는 않습니다.";

    /// <summary>
    /// 명령줄에서 보이는 권고 문장. 대화상자에서 고르거나 켜는 권고는 명령줄에서는 같은 일을 하는 옵션 이름을 덧붙인다(양은 같다).
    /// </summary>
    public static string CliText(PreValidateAdvice advice) => advice.Kind switch
    {
        PreValidateAdviceKind.SelectDelegate => $"{advice.Text} 명령줄에서는 --exclude-night에서 뺀 직원을 다시 포함하세요.",
        PreValidateAdviceKind.EnableRelaxation => $"{advice.Text} 명령줄에서는 --relax를 붙이세요.",
        _ => advice.Text,
    };

    /// <summary>각 문장 앞에 붙이는 들여 쓰기와 권고 줄, 권고가 하나라도 있으면 마지막에 붙는 주의 문장.</summary>
    public static IReadOnlyList<string> CliLines(IReadOnlyList<PreValidateIssue> issues)
    {
        var lines = new List<string>();
        bool hasAdvice = false;
        foreach (var issue in issues)
        {
            lines.Add($"  - {issue.Text}");
            foreach (var advice in issue.Advice)
            {
                hasAdvice = true;
                lines.Add($"      권고: {CliText(advice)}");
            }
        }

        if (hasAdvice)
        {
            lines.Add(AdviceDisclaimer);
        }

        return lines;
    }
}

using System.Text.RegularExpressions;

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
}

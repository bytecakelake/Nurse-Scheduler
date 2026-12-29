using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.ViewModels;

/// <summary>검색 상자의 조건 한 개(`팀:내과`, `역할:신규`). 값이 목록에 없으면 <see cref="Matched"/>가 false이고 아무도 걸리지 않는다.</summary>
public sealed record StaffCondition(string Key, string Value, bool Matched);

/// <summary>검색 상자의 글을 나눈 것: 이름에 들어 있어야 하는 낱말과 조건.</summary>
public sealed record StaffQuery(IReadOnlyList<string> Words, IReadOnlyList<StaffCondition> Conditions);

/// <summary>검색 상자 아래에 보이는 제안 하나. 고르면 글의 <see cref="ReplaceFrom"/>부터 <see cref="Insert"/>로 바뀐다.</summary>
public sealed record StaffSuggestion(string Label, string Detail, string Insert, int ReplaceFrom);

/// <summary>
/// 직원 목록의 검색: 이름 글자와 `팀:`, `역할:` 조건. 화면과 상관없는 계산이라 따로 시험한다.
/// 팀 이름에는 공백이나 쌍점이 들어 있을 수 있고 지운 팀은 같은 이름이 둘일 수 있으므로, 팀 조건의 값은 낱말 하나가 아니라
/// 목록에 있는 팀 이름(`내과(삭제한 팀)`처럼 목록에 보이는 이름) 중 가장 긴 것으로 읽는다.
/// </summary>
internal static class StaffSearch
{
    public const string TeamKey = "팀:";
    public const string RoleKey = "역할:";

    private static readonly string[] Keys = [TeamKey, RoleKey];
    private static readonly string[] Roles = [NurseNames.Role(NurseRole.Leader), NurseNames.Role(NurseRole.General), NurseNames.Role(NurseRole.Newbie)];

    /// <summary>글을 낱말과 조건으로 나눈다. <paramref name="teamLabels"/>는 목록에 보이는 모든 팀 이름이다. 값이 빈 조건(`팀:`)은 아직 쓰는 중이므로 무시한다.</summary>
    public static StaffQuery Parse(string text, IEnumerable<string> teamLabels)
    {
        var labels = teamLabels.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(l => l.Length).ToList();
        var words = new List<string>();
        var conditions = new List<StaffCondition>();
        int i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }

            string? key = Keys.FirstOrDefault(k => string.CompareOrdinal(text, i, k, 0, k.Length) == 0);
            int end = TokenEnd(text, i);
            if (key is null)
            {
                words.Add(text[i..end]);
                i = end;
                continue;
            }

            int valueStart = i + key.Length;
            var choices = key == TeamKey ? labels : Roles.AsEnumerable();
            string? choice = choices.FirstOrDefault(c => IsWholeValue(text, valueStart, c));
            if (choice is not null)
            {
                conditions.Add(new StaffCondition(key, choice, true));
                i = valueStart + choice.Length;
                continue;
            }

            if (end > valueStart)
            {
                conditions.Add(new StaffCondition(key, text[valueStart..end], false));
            }

            i = end;
        }

        return new StaffQuery(words, conditions);
    }

    // 값이 낱말 끝에서 끝나야 한다. `팀:내과`가 `팀:내과2`의 앞부분을 먹지 않는다.
    private static bool IsWholeValue(string text, int start, string value) =>
        string.Compare(text, start, value, 0, value.Length, StringComparison.OrdinalIgnoreCase) == 0
        && text.Length >= start + value.Length
        && (text.Length == start + value.Length || char.IsWhiteSpace(text[start + value.Length]));

    private static int TokenEnd(string text, int start)
    {
        int end = start;
        while (end < text.Length && !char.IsWhiteSpace(text[end]))
        {
            end++;
        }

        return end;
    }

    /// <summary>직원이 조건과 이름 낱말을 모두 만족하는지.</summary>
    public static bool Matches(StaffMemberEntity staff, StaffQuery query) =>
        query.Conditions.All(c => c.Matched && c.Key switch
        {
            TeamKey => string.Equals(staff.TeamLabel, c.Value, StringComparison.OrdinalIgnoreCase),
            _ => string.Equals(staff.RoleDisplayName, c.Value, StringComparison.OrdinalIgnoreCase),
        })
        && query.Words.All(w => staff.Name.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 글의 끝에서 쓰는 중인 조각에 맞는 제안. 끝에 가까운 `팀:` 또는 `역할:` 뒤의 글이 그 값의 앞부분이면 값을 제안하고(이미 다 쓴 값은 빼고),
    /// 아니면 마지막 낱말이 조건 이름의 앞부분일 때 조건 이름을 제안한다. 낱말이 빈 글(공백으로 끝남)이면 조건 이름을 모두 제안한다.
    /// <paramref name="shown"/>은 지금 목록에 나올 수 있는 직원이고 값 옆의 인원수를 센다. 지운 팀은 그 인원이 있을 때만 제안한다.
    /// </summary>
    public static List<StaffSuggestion> Suggest(string text, IReadOnlyList<StaffMemberEntity> shown, IEnumerable<(string Label, bool IsDeleted)> teams)
    {
        var teamValues = teams.GroupBy(t => t.Label, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Label: g.Key, Count: shown.Count(s => string.Equals(s.TeamLabel, g.Key, StringComparison.OrdinalIgnoreCase)), Keep: g.Any(t => !t.IsDeleted)))
            .ToList();
        var (at, start) = LastFragment(text, teamValues);
        if (at >= 0)
        {
            string key = Keys.First(k => string.CompareOrdinal(text, at, k, 0, k.Length) == 0);
            string fragment = text[(at + key.Length)..];
            var values = key == TeamKey
                ? teamValues.Where(v => v.Keep || v.Count > 0)
                    .Select(v => (v.Label, v.Count))
                : Roles.Select(r => (Label: r, Count: shown.Count(s => s.RoleDisplayName == r)));
            var found = values
                .Where(v => v.Label.StartsWith(fragment, StringComparison.OrdinalIgnoreCase) && !string.Equals(v.Label, fragment, StringComparison.OrdinalIgnoreCase))
                .Select(v => new StaffSuggestion(v.Label, $"{v.Count}명", key + v.Label + " ", at))
                .ToList();
            if (found.Count > 0)
            {
                return found;
            }
        }

        string last = text[start..];
        return Keys
            .Where(k => k.StartsWith(last, StringComparison.Ordinal) && k != last)
            .Select(k => new StaffSuggestion(k, string.Empty, k, start))
            .ToList();
    }

    /// <summary>제안을 골랐을 때의 새 글.</summary>
    public static string Apply(string text, StaffSuggestion suggestion) => text[..suggestion.ReplaceFrom] + suggestion.Insert;

    // 팀 이름에 든 `역할:`이나 `팀:`은 별개 조건이 아니다. 검색과 같이 가장 긴 팀 이름부터 읽는다.
    private static (int Key, int Start) LastFragment(string text, List<(string Label, int Count, bool Keep)> teams)
    {
        int key = -1, start = 0;
        for (int i = 0; i < text.Length;)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                start = ++i;
                continue;
            }

            start = i;
            if (string.CompareOrdinal(text, i, TeamKey, 0, TeamKey.Length) == 0)
            {
                key = i;
                int valueStart = i + TeamKey.Length;
                string fragment = text[valueStart..];
                if (teams.Any(t => (t.Keep || t.Count > 0) && t.Label.Length > fragment.Length
                    && t.Label.StartsWith(fragment, StringComparison.OrdinalIgnoreCase)))
                {
                    return (key, start);
                }

                int length = teams.Where(t => IsWholeValue(text, valueStart, t.Label)).Select(t => t.Label.Length).DefaultIfEmpty().Max();
                if (length > 0)
                {
                    i = valueStart + length;
                    continue;
                }
            }
            else if (string.CompareOrdinal(text, i, RoleKey, 0, RoleKey.Length) == 0)
            {
                key = i;
            }

            i = TokenEnd(text, i);
        }

        return (key, start);
    }
}

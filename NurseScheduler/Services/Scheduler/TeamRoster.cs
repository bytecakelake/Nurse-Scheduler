using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

/// <summary>
/// 근무표 하나가 다루는 팀 목록. 엔진, 사전 점검, 규칙 검사기가 같은 팀 집합을 쓰도록 한곳에서 정한다.
/// 직원이 없는 팀도 포함한다. 그 팀은 매일 낮·저녁·밤에 1명씩 필요한데 채울 사람이 없기 때문이다.
/// </summary>
internal static class TeamRoster
{
    /// <summary>
    /// <paramref name="teams"/>의 순서대로 팀을 돌려주고, 직원이 가리키는데 목록에 없는 팀은 번호 순으로 뒤에 덧붙인다.
    /// 덧붙인 팀의 이름은 직원에게 채워진 이름이고, 비어 있으면 "{번호}팀"이다.
    /// </summary>
    public static List<TeamEntity> Resolve(IEnumerable<TeamEntity>? teams, IEnumerable<StaffMemberEntity> staff)
    {
        var result = (teams ?? []).ToList();
        var known = result.Select(t => t.Id).ToHashSet();
        foreach (var group in staff.Where(s => !known.Contains(s.TeamId)).GroupBy(s => s.TeamId).OrderBy(g => g.Key))
        {
            string name = group.Select(s => s.TeamDisplayName).FirstOrDefault(n => n.Length > 0) ?? $"{group.Key}팀";
            result.Add(new TeamEntity { Id = group.Key, Name = name });
        }

        return result;
    }
}

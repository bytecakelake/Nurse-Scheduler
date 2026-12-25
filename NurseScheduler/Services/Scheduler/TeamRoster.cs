using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

/// <summary>
/// 근무표 하나가 다루는 팀 목록. 엔진, 사전 점검, 규칙 검사기, 로그가 같은 팀 집합을 쓰도록 한곳에서 정한다.
/// 어느 팀이 그 달에 있는지는 <see cref="StaffRoster.TeamsIn"/>이 정한다.
/// 직원이 없는 팀도 포함한다. 그 팀은 매일 낮·저녁·밤에 1명씩 필요한데 채울 사람이 없기 때문이다.
/// </summary>
internal static class TeamRoster
{
    /// <summary>
    /// 그 달의 팀(<see cref="StaffRoster.TeamsIn"/>)을 돌려주고, 그 달에 일하는 직원이 가리키는데 목록에 없는 팀은 번호 순으로 뒤에 "{번호}팀"이라는 이름으로 덧붙인다.
    /// <paramref name="staff"/>에는 퇴사한 직원이 섞여 있어도 된다.
    /// </summary>
    public static List<TeamEntity> Resolve(IEnumerable<TeamEntity>? teams, IEnumerable<StaffMemberEntity> staff, int year, int month)
    {
        var members = staff.ToList();
        var result = StaffRoster.TeamsIn(teams ?? [], members, year, month);
        var known = result.Select(t => t.Id).ToHashSet();
        foreach (var group in StaffRoster.WorkingIn(members, year, month).Where(s => !known.Contains(s.TeamId)).GroupBy(s => s.TeamId).OrderBy(g => g.Key))
        {
            result.Add(new TeamEntity { Id = group.Key, Name = $"{group.Key}팀" });
        }

        return result;
    }

    /// <summary>
    /// 저장된 근무표가 다루는 팀: 그 달의 팀과, 그 달에 더는 없지만 근무표에 직원의 줄이 남은 지운 팀(퇴사를 나중에 앞당긴 경우).
    /// 줄을 저장될 때의 모습대로 세려면 그 직원의 팀도 함께 세어야 한다(<see cref="StaffRoster.InRoster"/>).
    /// </summary>
    public static List<TeamEntity> ResolveSaved(IEnumerable<TeamEntity>? teams, IEnumerable<StaffMemberEntity> staff, int year, int month, IEnumerable<uint> rosterStaffIds)
    {
        var members = staff.ToList();
        var all = (teams ?? []).ToList();
        var result = Resolve(all, members, year, month);
        var inMonth = result.Select(t => t.Id).ToHashSet();
        var withRows = StaffRoster.InRoster(members, year, month, rosterStaffIds).Select(s => s.TeamId).ToHashSet();
        result.AddRange(all.Where(t => !inMonth.Contains(t.Id) && withRows.Contains(t.Id)));
        return [.. result.OrderBy(t => t.Id)];
    }

    /// <summary>
    /// 사람이 읽는 글에 쓸 팀 이름. 지운 팀의 이름을 같은 목록의 다른 팀이 쓰고 있으면 `내과(삭제한 팀)`으로 구별하고, 그 밖에는 이름 그대로다.
    /// <paramref name="teams"/>는 글이 다루는 범위의 팀이다(근무표는 그 달의 팀). 엑셀은 이 이름을 쓰지 않고 팀 이름 그대로 쓴다.
    /// </summary>
    public static string Label(TeamEntity team, IEnumerable<TeamEntity> teams) =>
        team.IsDeleted && teams.Any(t => t.Id != team.Id && t.Name == team.Name) ? $"{team.Name}(삭제한 팀)" : team.Name;
}

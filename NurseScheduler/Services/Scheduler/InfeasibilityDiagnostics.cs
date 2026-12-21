using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

public class InfeasibilityDiagnostics
{
    public static (bool IsValid, List<string> Issues) PreValidate(ScheduleRequest request)
    {
        var issues = new List<string>();
        int daysInMonth = DateTime.DaysInMonth(request.Year, request.Month);

        var team1Staff = request.StaffMembers.Where(s => s.Team == NurseTeam.Team1).ToList();
        var team2Staff = request.StaffMembers.Where(s => s.Team == NurseTeam.Team2).ToList();

        // 1. Staff capacity checks
        if (team1Staff.Count < 3)
        {
            issues.Add($"[1팀 인력 부족] 1팀에는 간호사가 3명 이상 있어야 합니다(현재 {team1Staff.Count}명). 매일 낮(D), 저녁(E), 밤(N)에 1명씩 배정해야 하기 때문입니다.");
        }
        if (team2Staff.Count < 3)
        {
            issues.Add($"[2팀 인력 부족] 2팀에는 간호사가 3명 이상 있어야 합니다(현재 {team2Staff.Count}명). 매일 낮(D), 저녁(E), 밤(N)에 1명씩 배정해야 하기 때문입니다.");
        }

        var team1Leaders = team1Staff.Where(s => s.Role == NurseRole.Leader).ToList();
        var team2Leaders = team2Staff.Where(s => s.Role == NurseRole.Leader).ToList();

        // 2. Leader constraints check: Leaders cannot work E. If all members in a team are Leaders, E cannot be covered.
        var team1NonLeaders = team1Staff.Where(s => s.Role != NurseRole.Leader).ToList();
        var team2NonLeaders = team2Staff.Where(s => s.Role != NurseRole.Leader).ToList();

        if (team1NonLeaders.Count == 0 && team1Staff.Count > 0)
        {
            issues.Add("[1팀 역할 구성] 1팀에 리더만 있습니다. 리더는 저녁(E) 근무를 하지 않으므로 저녁 근무자를 배정할 수 없습니다.");
        }
        if (team2NonLeaders.Count == 0 && team2Staff.Count > 0)
        {
            issues.Add("[2팀 역할 구성] 2팀에 리더만 있습니다. 리더는 저녁(E) 근무를 하지 않으므로 저녁 근무자를 배정할 수 없습니다.");
        }

        // 3. Night shifts capacity check
        // Total night shifts required in month = 2 * daysInMonth (1 per team per day)
        // Leaders must do exactly 4 nights each.
        int totalNightRequired = 2 * daysInMonth;
        int leaderNightCapacity = (team1Leaders.Count + team2Leaders.Count) * 4;
        int delegateNightNeeded = totalNightRequired - leaderNightCapacity;

        var delegates = request.StaffMembers.Where(s => request.LeaderNightDelegates.Contains(s.Id)).ToList();
        var nonLeaderDelegates = delegates.Where(s => s.Role != NurseRole.Leader).ToList();

        if (delegateNightNeeded > 0 && nonLeaderDelegates.Count == 0)
        {
            issues.Add($"[추가 밤 근무자 미지정] 이번 달 밤 근무 {totalNightRequired}회 중 리더가 4회씩 맡는 {leaderNightCapacity}회를 빼면 {delegateNightNeeded}회가 남습니다. 남은 밤 근무를 맡을 일반·신규 간호사를 추가 밤 근무자로 선택해 주세요.");
        }

        // 4. Daily wanted-off density check
        var wantedByDayTeam = new Dictionary<(int Day, NurseTeam Team), int>();
        foreach (var w in request.WantedRequests)
        {
            if (w.Year == request.Year && w.Month == request.Month)
            {
                var staff = request.StaffMembers.FirstOrDefault(s => s.Id == w.StaffMemberId);
                if (staff != null)
                {
                    var key = (w.Day, staff.Team);
                    wantedByDayTeam[key] = wantedByDayTeam.GetValueOrDefault(key, 0) + 1;
                }
            }
        }

        foreach (var (key, count) in wantedByDayTeam)
        {
            var totalInTeam = key.Team == NurseTeam.Team1 ? team1Staff.Count : team2Staff.Count;
            int available = totalInTeam - count;
            // Needs at least 3 workers for D, E, N (and potentially +1 for M on Mon/Fri)
            if (available < 3)
            {
                issues.Add($"[희망 휴무 겹침] {key.Day}일 {TeamName(key.Team)} 희망 휴무가 {count}명이라 근무할 수 있는 사람이 {available}명뿐입니다. 낮·저녁·밤에 1명씩, 최소 3명이 필요합니다.");
            }
        }

        // 5. Carryover 4-consecutive work day check for Day 1
        foreach (var staff in request.StaffMembers)
        {
            if (request.Carryover.TryGetValue(staff.Id, out var carry))
            {
                if (carry.ConsecutiveWorkDaysAtMonthEnd >= 4)
                {
                    // Staff MUST have OFF on Day 1
                    // Check if staff has wanted off or if team still has enough workers
                }
            }
        }

        return (issues.Count == 0, issues);
    }

    public static List<string> DiagnoseSolverFailure(ScheduleRequest request)
    {
        var diagnostics = new List<string>();
        int daysInMonth = DateTime.DaysInMonth(request.Year, request.Month);

        diagnostics.Add("모든 근무 규칙을 동시에 지키는 스케줄을 찾지 못했습니다.");
        diagnostics.Add("원인일 수 있는 항목:");

        // Check leader night block feasibility
        var leaders = request.StaffMembers.Where(s => s.Role == NurseRole.Leader).ToList();
        foreach (var leader in leaders)
        {
            var leaderWanted = request.WantedRequests
                .Where(w => w.StaffMemberId == leader.Id && w.Year == request.Year && w.Month == request.Month)
                .Select(w => w.Day)
                .ToHashSet();

            if (leaderWanted.Count > (daysInMonth - 8))
            {
                diagnostics.Add($"- 리더 '{leader.Name}'의 희망 휴무가 {leaderWanted.Count}일이라, 밤 근무 2일 연속 2번(총 4회)과 그 뒤 이틀 휴무를 넣을 자리가 부족합니다.");
            }
        }

        // Check night delegate count vs required nights
        int totalNightRequired = 2 * daysInMonth;
        int leaderNightCapacity = leaders.Count * 4;
        int delegateNightNeeded = Math.Max(0, totalNightRequired - leaderNightCapacity);
        var delegates = request.StaffMembers.Where(s => request.LeaderNightDelegates.Contains(s.Id)).ToList();

        if (delegates.Count > 0)
        {
            double nightsPerDelegate = (double)delegateNightNeeded / delegates.Count;
            if (nightsPerDelegate > 15)
            {
                diagnostics.Add($"- 추가 밤 근무자 {delegates.Count}명이 밤 근무 {delegateNightNeeded}회를 나눠 맡아야 합니다(1인당 평균 {nightsPerDelegate:F1}회). 밤 근무는 3일 연속까지만 할 수 있고 끝나면 이틀을 쉬어야 하므로, 추가 밤 근무자를 더 선택해 주세요.");
            }
        }

        diagnostics.Add("- 희망 휴무(W) 날짜를 일부 조정하거나 추가 밤 근무자를 더 선택한 뒤 다시 만들어 주세요.");

        return diagnostics;
    }

    private static string TeamName(NurseTeam team) => team == NurseTeam.Team1 ? "1팀" : "2팀";
}

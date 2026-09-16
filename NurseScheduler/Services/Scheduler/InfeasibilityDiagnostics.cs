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
            issues.Add($"[팀 1 인력 부족] 팀 1에 최소 3명의 간호사가 필요합니다 (현재: {team1Staff.Count}명). 매일 D, E, N에 각 1명이 필수입니다.");
        }
        if (team2Staff.Count < 3)
        {
            issues.Add($"[팀 2 인력 부족] 팀 2에 최소 3명의 간호사가 필요합니다 (현재: {team2Staff.Count}명). 매일 D, E, N에 각 1명이 필수입니다.");
        }

        var team1Leaders = team1Staff.Where(s => s.Role == NurseRole.Leader).ToList();
        var team2Leaders = team2Staff.Where(s => s.Role == NurseRole.Leader).ToList();

        // 2. Leader constraints check: Leaders cannot work E. If all members in a team are Leaders, E cannot be covered.
        var team1NonLeaders = team1Staff.Where(s => s.Role != NurseRole.Leader).ToList();
        var team2NonLeaders = team2Staff.Where(s => s.Role != NurseRole.Leader).ToList();

        if (team1NonLeaders.Count == 0 && team1Staff.Count > 0)
        {
            issues.Add("[팀 1 역할 불균형] 팀 1에 Leader만 존재합니다. Leader는 Evening(E) 근무가 금지되므로 E 근무자를 배정할 수 없습니다.");
        }
        if (team2NonLeaders.Count == 0 && team2Staff.Count > 0)
        {
            issues.Add("[팀 2 역할 불균형] 팀 2에 Leader만 존재합니다. Leader는 Evening(E) 근무가 금지되므로 E 근무자를 배정할 수 없습니다.");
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
            issues.Add($"[야간 대리자(Night Delegate) 미지정] 총 야간 근무 {totalNightRequired}회 중 Leader가 4회씩 ({leaderNightCapacity}회) 수행 후 남은 {delegateNightNeeded}회를 전담할 야간 대리자(General/Newbie)를 선택해야 합니다.");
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
                issues.Add($"[희망 휴무(Wanted-Off) 충돌] {key.Day}일 {key.Team}에 희망 휴무 인원({count}명)이 너무 많아 최소 근무 인원 3명(D, E, N)을 충족할 수 없습니다 (가용 인원: {available}명).");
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

        diagnostics.Add("CP-SAT 솔버가 주어진 모든 하드 제약조건을 동시에 만족하는 해를 찾지 못했습니다.");
        diagnostics.Add("가능한 충돌 원인 분석:");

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
                diagnostics.Add($"- Leader '{leader.Name}'의 희망 휴무일이 너무 많아 ({leaderWanted.Count}일) 2일 연속 야간 근무 2블록(총 4일 N 및 각 블록 후 2일 OFF)을 배치하기 어렵습니다.");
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
                diagnostics.Add($"- 지정된 야간 대리자 인원({delegates.Count}명) 대비 배정되어야 할 잔여 야간 근무({delegateNightNeeded}회)가 너무 많습니다 (1인당 평균 {nightsPerDelegate:F1}회 N). 3일 초과 연속 야간 금지 및 2일 휴무 제약으로 인해 충돌이 발생할 수 있으니 대리자를 추가해 주세요.");
            }
        }

        diagnostics.Add("- 희망 휴무(W) 날짜를 일부 조정하거나, 야간 대리자를 추가 지정하여 다시 시도해 주세요.");

        return diagnostics;
    }
}


using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

/// <summary>
/// 솔버를 돌리기 전에, 입력만 보고도 확실히 불가능한 조건을 찾아 사람이 읽을 수 있게 알려 준다.
/// 여기의 점검은 모두 "필요조건"이다. 통과하지 못하면 어떤 근무표도 만들 수 없고,
/// 통과해도 불가능할 수 있다(그 경우 엔진이 솔버로 부딪히는 조건을 찾는다).
/// </summary>
public static class InfeasibilityDiagnostics
{
    public static (bool IsValid, List<string> Issues) PreValidate(ScheduleRequest request)
    {
        var issues = new List<string>();
        int days = DateTime.DaysInMonth(request.Year, request.Month);
        var staff = request.WorkingStaff;
        var teams = request.MonthTeams;
        var (minOff, maxOff) = RosterMath.OffDaysRange(request.Year, request.Month, staff.Count, teams.Count);

        var wantedByStaff = request.WantedRequests
            .Where(w => w.Year == request.Year && w.Month == request.Month && w.Day >= 1 && w.Day <= days)
            .GroupBy(w => w.StaffMemberId)
            .ToDictionary(g => g.Key, g => g.Select(w => w.Day).ToHashSet());
        HashSet<int> WantedOf(uint id) => wantedByStaff.TryGetValue(id, out var set) ? set : [];

        foreach (var team in teams)
        {
            string teamName = TeamRoster.Label(team, teams);
            var members = staff.Where(s => s.TeamId == team.Id).ToList();

            // 1~3. 팀 인원, 역할 구성, 근무 용량
            foreach (var issue in StaffingIssues(team, teams, members, days, minOff, maxOff))
            {
                issues.Add(issue.Text);
            }

            if (members.Count < 3)
            {
                continue;
            }

            var leaders = members.Where(s => s.Role == NurseRole.Leader).ToList();
            var nonLeaders = members.Where(s => s.Role != NurseRole.Leader).ToList();

            // 4. 팀 밤 근무: 리더가 4회씩, 나머지는 이 팀의 추가 밤 근무자만 맡는다.
            int leaderNights = leaders.Count * RosterMath.LeaderNights;
            var delegates = nonLeaders.Where(s => request.LeaderNightDelegates.Contains(s.Id)).ToList();

            // 추가 밤 근무자의 근속 순서(하드 제약)를 가리려면 근속 월수가 있어야 한다. 입력하지 않은 사람이 하나라도 있으면 만들지 않는다.
            var untenured = delegates.Where(s => s.TenureMonths is null).ToList();
            if (untenured.Count > 0)
            {
                issues.Add($"[{teamName} 근속 월수 입력 필요] {teamName} 추가 밤 근무자 중 {string.Join(", ", untenured.Select(s => $"'{s.Name}'"))}의 근속 월수가 입력되지 않았습니다. " +
                           "같은 팀 추가 밤 근무자 사이에서는 근속이 긴 사람이 밤 근무를 더 많이 하지 않아야 하므로, 직원 화면에서 근속 월수를 입력해 주세요. " +
                           "밤 근무를 맡기지 않을 사람이면 생성하기 대화상자에서 추가 밤 근무자 선택을 풀어도 됩니다.");
            }

            if (leaderNights > days)
            {
                issues.Add($"[{teamName} 리더 수] {teamName} 리더 {leaders.Count}명이 4회씩 밤 근무를 하면 {leaderNights}회로, 한 달 밤 근무 {days}회보다 많습니다.");
                continue;
            }

            int remaining = days - leaderNights;
            if (remaining > delegates.Count * RosterMath.MaxNightsPerMonth && delegates.Count > 0)
            {
                issues.Add($"[{teamName} 추가 밤 근무자 부족(1인 월 {RosterMath.MaxNightsPerMonth}회 제한)] {teamName} 밤 근무 {days}회 중 리더가 맡는 {leaderNights}회를 빼면 {remaining}회가 남는데, " +
                           $"한 사람이 한 달에 밤 근무를 {RosterMath.MaxNightsPerMonth}회까지만 할 수 있어 추가 밤 근무자 {delegates.Count}명({string.Join(", ", delegates.Select(s => s.Name))})은 최대 {delegates.Count * RosterMath.MaxNightsPerMonth}회만 맡습니다. " +
                           $"추가 밤 근무자를 {RosterMath.AdditionalNightStaffNeeded(days, leaders.Count)}명 이상 선택해 주세요.");
            }

            if (remaining > 0 && delegates.Count == 0)
            {
                issues.Add($"[{teamName} 추가 밤 근무자 없음] {teamName} 밤 근무 {days}회 중 리더가 맡는 {leaderNights}회를 빼면 {remaining}회가 남습니다. " +
                           $"{teamName}의 일반·신규 간호사 중에서 추가 밤 근무자를 선택해 주세요(다른 팀 사람은 이 팀 밤 근무를 맡을 수 없습니다).");
            }
            else if (remaining > 0)
            {
                int nightCapacity = delegates.Sum(s => Math.Min(
                    RosterMath.MaxNightsPerPerson(days, s.MaxConsecutiveDays),
                    Math.Min(days - minOff, days - WantedOf(s.Id).Count)));
                if (nightCapacity < remaining)
                {
                    issues.Add($"[{teamName} 추가 밤 근무자 부족] {teamName} 추가 밤 근무자 {delegates.Count}명({string.Join(", ", delegates.Select(s => s.Name))})이 " +
                               $"밤 근무 {remaining}회를 맡아야 하는데, 연속 근무 제한과 밤 근무 뒤 이틀 휴무를 지키면 최대 {nightCapacity}회만 가능합니다. " +
                               "추가 밤 근무자를 더 선택해 주세요.");
                }
            }

            // 5. 날짜별 희망 휴무 겹침: 그날 근무할 사람이 3명 미만
            for (int d = 1; d <= days; d++)
            {
                int off = members.Count(s => WantedOf(s.Id).Contains(d));
                if (off > 0 && members.Count - off < 3)
                {
                    issues.Add($"[희망 휴무 겹침] {d}일 {teamName} 희망 휴무가 {off}명이라 근무할 수 있는 사람이 {members.Count - off}명뿐입니다. 낮·저녁·밤에 1명씩, 최소 3명이 필요합니다.");
                }
            }
        }

        foreach (var s in staff)
        {
            var wanted = WantedOf(s.Id);

            // 6. 희망 휴무가 월 휴무 상한보다 많다
            if (wanted.Count > maxOff)
            {
                issues.Add($"[희망 휴무 초과] '{s.Name}'의 희망 휴무가 {wanted.Count}일인데, 휴무를 전 직원에게 고르게 나누면 한 사람당 최대 {maxOff}일입니다.");
            }

            // 7. 전월 마지막 날 밤 근무 뒤 1일 희망 휴무
            if (wanted.Contains(1) && request.Carryover.TryGetValue(s.Id, out var carry) &&
                carry.Last4DaysShifts.LastOrDefault() == ShiftCodes.Night)
            {
                issues.Add($"[희망 휴무 전날 밤 근무] '{s.Name}'의 전월 마지막 근무가 밤 근무라 1일을 희망 휴무로 둘 수 없습니다(희망 휴무 전날 밤 근무 금지).");
            }

            // 8. 리더의 밤 근무 2일 연속 2번을 넣을 자리
            if (s.Role == NurseRole.Leader && s.MaxConsecutiveDays < 2)
            {
                issues.Add($"[리더 연속 근무일] 리더 '{s.Name}'의 최대 연속 근무일이 {s.MaxConsecutiveDays}일이라 밤 근무 2일 연속을 맡을 수 없습니다. 2일 이상으로 바꿔 주세요.");
            }
            else if (s.Role == NurseRole.Leader && !HasRoomForLeaderNights(days, wanted))
            {
                issues.Add($"[리더 밤 근무 자리 부족] 리더 '{s.Name}'의 희망 휴무({string.Join(", ", wanted.Order())}일) 때문에 " +
                           "밤 근무 2일 연속 2번과 그 뒤 이틀 휴무를 넣을 자리가 없습니다.");
            }
        }

        return (issues.Count == 0, issues);
    }

    /// <summary>
    /// 팀에 사람이 모자라 생기는 사전 점검 결과(팀 인원, 역할 구성, 근무 용량)를 팀마다 돌려준다. 직원 화면이 팀 옆에 표시를 붙이는 데 쓰며,
    /// 새 규칙은 없고 <see cref="PreValidate"/>가 쓰는 같은 점검이다.
    /// </summary>
    public static List<TeamStaffingIssue> TeamStaffing(ScheduleRequest request)
    {
        int days = DateTime.DaysInMonth(request.Year, request.Month);
        var staff = request.WorkingStaff;
        var teams = request.MonthTeams;
        var (minOff, maxOff) = RosterMath.OffDaysRange(request.Year, request.Month, staff.Count, teams.Count);
        return [.. teams.SelectMany(team => StaffingIssues(team, teams, staff.Where(s => s.TeamId == team.Id).ToList(), days, minOff, maxOff))];
    }

    // 팀 인원이 3명 미만이면 다른 점검은 의미가 없으므로 그것 하나만 돌려준다.
    private static List<TeamStaffingIssue> StaffingIssues(TeamEntity team, IReadOnlyList<TeamEntity> teams, List<StaffMemberEntity> members, int days, int minOff, int maxOff)
    {
        string teamName = TeamRoster.Label(team, teams);
        var found = new List<TeamStaffingIssue>();

        // 1. 팀 인원: 매일 낮·저녁·밤에 1명씩
        if (members.Count < 3)
        {
            found.Add(new TeamStaffingIssue(team.Id, "인력 부족",
                $"[{teamName} 인력 부족] {teamName}에는 간호사가 3명 이상 있어야 합니다(현재 {members.Count}명). 매일 낮(D), 저녁(E), 밤(N)에 1명씩 배정해야 하기 때문입니다." +
                (team.IsDeleted ? DeletedTeamAdvice()
                 : members.Count == 0 ? " 간호사가 없는 팀은 간호사를 이 팀으로 옮기거나, 쓰지 않는 팀이면 삭제해 주세요(지난 근무표는 그대로 남습니다)." : string.Empty)));
            return found;
        }

        // 2. 리더는 저녁 근무를 하지 않는다
        if (members.All(s => s.Role == NurseRole.Leader))
        {
            found.Add(new TeamStaffingIssue(team.Id, "역할 구성",
                $"[{teamName} 역할 구성] {teamName}에 리더만 있습니다. 리더는 저녁(E) 근무를 하지 않으므로 저녁 근무자를 배정할 수 없습니다."));
        }

        // 3. 팀 근무 용량: 휴무를 전 직원에게 고르게 나누면 1인당 근무 상한이 정해진다.
        int needed = 3 * days;
        int capacity = members.Sum(s => Math.Min(days - minOff, RosterMath.MaxWorkDaysByConsecutiveLimit(days, s.MaxConsecutiveDays)));
        if (capacity < needed)
        {
            found.Add(new TeamStaffingIssue(team.Id, "근무 인원 부족",
                $"[{teamName} 근무 인원 부족] {teamName}에서는 매일 3명씩 한 달 {needed}회 근무해야 하는데, " +
                $"휴무를 전 직원에게 {minOff}~{maxOff}일씩 고르게 나누면 {members.Count}명이 최대 {capacity}회만 근무할 수 있습니다. " +
                (team.IsDeleted ? DeletedTeamAdvice() : $"{teamName} 인원을 늘리거나 다른 팀에서 옮겨 주세요.")));
        }

        // 4. 밤 근무를 맡을 사람: 리더가 아닌 직원이 추가 밤 근무자 필요 인원보다 적으면 누구를 고르든 밤 근무 7회 제한 때문에 채울 수 없다.
        int leaderCount = members.Count(s => s.Role == NurseRole.Leader);
        int nonLeaderCount = members.Count - leaderCount;
        int nightStaffNeeded = RosterMath.AdditionalNightStaffNeeded(days, leaderCount);
        if (nonLeaderCount < nightStaffNeeded)
        {
            found.Add(new TeamStaffingIssue(team.Id, NightStaffShortTitle,
                $"[{teamName} {NightStaffShortTitle}] {teamName} 밤 근무 {days}회 중 리더 {leaderCount}명이 맡는 {leaderCount * RosterMath.LeaderNights}회를 빼면 {days - leaderCount * RosterMath.LeaderNights}회가 남는데, " +
                $"한 사람이 한 달에 밤 근무를 {RosterMath.MaxNightsPerMonth}회까지만 할 수 있어 리더가 아닌 간호사가 {nightStaffNeeded}명 이상 있어야 합니다(현재 {nonLeaderCount}명). " +
                (team.IsDeleted ? DeletedTeamAdvice() : $"{teamName} 인원을 늘리거나 다른 팀에서 옮겨 주세요.")));
        }

        return found;
    }

    /// <summary>팀의 리더가 아닌 직원이 추가 밤 근무자 필요 인원보다 적다는 사전 점검 결과의 짧은 이름.</summary>
    public const string NightStaffShortTitle = "밤 근무 인원 부족";

    // 지운 팀으로는 직원을 옮길 수 없다(저장소가 거절한다). 직원의 팀과 마지막 근무 달은 직원 화면에서 바꾼다.
    private static string DeletedTeamAdvice() =>
        " 이 팀은 삭제했지만 이번 달에도 일하는 직원이 있습니다. 직원을 다른 팀으로 옮기거나, 마지막 근무 달을 이번 달보다 앞으로 바꾸거나, " +
        "퇴사를 취소해 팀을 다시 쓸 수 있게 해 주세요(같은 이름의 팀이 있으면 그 팀의 이름을 먼저 바꿔야 합니다).";

    /// <summary>
    /// 희망 휴무만 보고 리더의 밤 근무 블록(NN, 뒤로 이틀 휴무) 두 개를 겹치지 않게 넣을 수 있는지 확인한다.
    /// 블록은 희망 휴무 날에 둘 수 없고, 블록 바로 다음 날도 희망 휴무이면 안 된다(희망 휴무 전날 밤 근무 금지).
    /// </summary>
    internal static bool HasRoomForLeaderNights(int days, IReadOnlySet<int> wanted)
    {
        var starts = new List<int>();
        for (int d = 1; d < days; d++)
        {
            if (!wanted.Contains(d) && !wanted.Contains(d + 1) && !wanted.Contains(d + 2))
            {
                starts.Add(d);
            }
        }

        // 두 블록 사이에는 이틀 휴무가 필요하다: 두 번째 블록 시작 >= 첫 블록 시작 + 4
        return starts.Count > 0 && starts.Any(p => starts.Any(q => q >= p + 4));
    }
}

/// <summary>팀 하나에 사람이 모자라다는 사전 점검 결과. <see cref="Title"/>은 짧은 이름, <see cref="Text"/>는 사전 점검 문장 전체다.</summary>
public sealed record TeamStaffingIssue(int TeamId, string Title, string Text);

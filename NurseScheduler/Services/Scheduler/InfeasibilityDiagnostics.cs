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
        var (isValid, detailed) = PreValidateDetailed(request, withAdvice: false);
        return (isValid, [.. detailed.Select(i => i.Text)]);
    }

    /// <summary>
    /// 사전 점검 결과를 문장과 구조화된 고칠 방법(<see cref="PreValidateAdvice"/>)으로 함께 돌려준다.
    /// 조언은 문장을 만드는 같은 식에서 계산하고, 안전하게 계산할 수 없는 조언은 붙이지 않는다.
    /// 삭제한 팀에는 직원을 옮기라는 조언을 붙이지 않는다(저장소가 지운 팀으로의 이동을 거절한다).
    /// 조언을 쓰지 않는 호출(엔진, <see cref="PreValidate"/>)은 <paramref name="withAdvice"/>를 끄면 조언 계산(희망 휴무 조합 검색 등)을 건너뛴다.
    /// </summary>
    public static (bool IsValid, List<PreValidateIssue> Issues) PreValidateDetailed(ScheduleRequest request, bool withAdvice = true)
    {
        var issues = new List<PreValidateIssue>();
        void Add(string text, List<PreValidateAdvice>? advice = null) => issues.Add(new PreValidateIssue(text, advice ?? []));
        List<PreValidateAdvice>? Advise(Func<List<PreValidateAdvice>?> advice) => PreValidateAdvisor.Run(withAdvice, advice);

        int days = DateTime.DaysInMonth(request.Year, request.Month);
        var staff = request.WorkingStaff;
        var teams = request.MonthTeams;
        var (minOff, maxOff) = RelaxationPlanner.OffDayBounds(request);

        var wantedByStaff = request.WantedRequests
            .Where(w => w.Year == request.Year && w.Month == request.Month && w.Day >= 1 && w.Day <= days)
            .GroupBy(w => w.StaffMemberId)
            .ToDictionary(g => g.Key, g => g.Select(w => w.Day).ToHashSet());
        HashSet<int> WantedOf(uint id) => wantedByStaff.TryGetValue(id, out var set) ? set : [];

        // 0. 휴무 기준: 휴무 합계가 휴무 기준(토요일과 일요일 수 + 1일)의 합보다 모자란데 완화를 허락하지 않았거나 허락한 완화로도 메우지 못한다.
        // 팀에 사람이 3명보다 적으면 아래 팀 점검이 먼저 알리므로 겹쳐 알리지 않는다.
        if (teams.All(team => staff.Count(s => s.TeamId == team.Id) >= 3) && RelaxationPlanner.FeasibleStages(request).Count == 0)
        {
            var offDayBasis = OffDayBasisIssue(request, staff.Count, teams.Count, withAdvice);
            Add(offDayBasis.Text, offDayBasis.Advice);
        }

        foreach (var team in teams)
        {
            string teamName = TeamRoster.Label(team, teams);
            var members = staff.Where(s => s.TeamId == team.Id).ToList();

            // 1~3. 팀 인원, 역할 구성, 근무 용량
            foreach (var finding in StaffingFindings(request, team, teams, members, days, minOff, maxOff, withAdvice))
            {
                Add(finding.Text, finding.Advice);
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
                Add($"[{teamName} 근속 월수 입력 필요] {teamName} 추가 밤 근무자 중 {string.Join(", ", untenured.Select(s => $"'{s.Name}'"))}의 근속 월수가 입력되지 않았습니다. " +
                           "같은 팀 추가 밤 근무자 사이에서는 근속이 긴 사람이 밤 근무를 더 많이 하지 않아야 하므로, 직원 화면에서 근속 월수를 입력해 주세요. " +
                           "밤 근무를 맡기지 않을 사람이면 생성하기 대화상자에서 추가 밤 근무자 선택을 풀어도 됩니다.",
                    Advise(() => PreValidateAdvisor.EnterTenure(untenured)));
            }

            if (leaderNights > days)
            {
                Add($"[{teamName} 리더 수] {teamName} 리더 {leaders.Count}명이 4회씩 밤 근무를 하면 {leaderNights}회로, 한 달 밤 근무 {days}회보다 많습니다.",
                    Advise(() => PreValidateAdvisor.ExtraLeaders(team, teamName, leaders.Count, days)));
                continue;
            }

            int remaining = days - leaderNights;

            // 팀에 리더가 아닌 직원이 필요한 수보다 적으면 팀 점검이 이미 알리므로, 더 선택하라는 안내는 하지 않는다.
            bool teamShort = nonLeaders.Count < RosterMath.AdditionalNightStaffNeeded(days, leaders.Count, minOff);
            if (remaining > 0 && delegates.Count == 0)
            {
                Add($"[{teamName} 추가 밤 근무자 없음] {teamName} 밤 근무 {days}회 중 리더가 맡는 {leaderNights}회를 빼면 {remaining}회가 남습니다. " +
                           $"{teamName}의 일반·신규 간호사 중에서 추가 밤 근무자를 선택해 주세요(다른 팀 사람은 이 팀 밤 근무를 맡을 수 없습니다).",
                    teamShort ? null : Advise(() => PreValidateAdvisor.Delegates(request, team, teamName, [], remaining, nonLeaders.Count, nonLeaders.Count, days, minOff)));
            }
            else if (remaining > 0 && !teamShort)
            {
                // 한 사람의 상한은 월 7회와 밤 근무 간격 규칙(희망 휴무·월 휴무 포함) 중 작은 쪽이다.
                int nightCapacity = delegates.Sum(s => RosterMath.MaxNightsPerPerson(days, s.MaxConsecutiveDays, Math.Max(minOff, WantedOf(s.Id).Count)));
                if (nightCapacity < remaining)
                {
                    int needMore = RosterMath.AdditionalNightStaffNeeded(days, leaders.Count, minOff);
                    var shortRun = delegates.Where(s => s.MaxConsecutiveDays < 3).ToList();
                    string runNote = shortRun.Count == 0
                        ? string.Empty
                        : $" 연속 근무 상한이 3일보다 짧은 {string.Join(", ", shortRun.Select(s => $"'{s.Name}'({s.MaxConsecutiveDays}일)"))}은 밤 근무 묶음이 그만큼 짧아 더 적게 맡습니다.";
                    // 새로 고르는 사람은 1인 상한이 가장 큰 경우(연속 근무 한도 최대)로 세므로, 권고는 이보다 적지 않은 최소 인원이다.
                    var advice = Advise(() => PreValidateAdvisor.Delegates(request, team, teamName,
                        [.. delegates.Select(s => new PreValidateAdvisor.DelegateFact(s.Id, s.Name, s.MaxConsecutiveDays, WantedOf(s.Id).Count))],
                        remaining, nonLeaders.Count - delegates.Count, nonLeaders.Count, days, minOff));
                    Add($"[{teamName} 추가 밤 근무자 부족] {teamName} 밤 근무 {days}회 중 리더가 맡는 {leaderNights}회를 빼면 {remaining}회가 남는데, " +
                               $"한 사람이 한 달에 밤 근무를 {RosterMath.MaxNightsPerMonth}회까지만 할 수 있고, 밤 근무 묶음마다 뒤 이틀 휴무와 다음 묶음 전 낮·저녁·M 근무 하루가 필요하며 월 휴무도 지켜야 해서 " +
                               $"추가 밤 근무자 {delegates.Count}명({string.Join(", ", delegates.Select(s => s.Name))})은 최대 {nightCapacity}회만 맡습니다.{runNote} " +
                               (needMore > delegates.Count ? $"추가 밤 근무자를 {needMore}명 이상 선택해 주세요." : "추가 밤 근무자를 더 선택해 주세요."),
                        advice);
                }
            }

            // 5. 날짜별 희망 휴무 겹침: 그날 근무할 사람이 3명 미만
            for (int d = 1; d <= days; d++)
            {
                int off = members.Count(s => WantedOf(s.Id).Contains(d));
                if (off > 0 && members.Count - off < 3)
                {
                    Add($"[희망 휴무 겹침] {d}일 {teamName} 희망 휴무가 {off}명이라 근무할 수 있는 사람이 {members.Count - off}명뿐입니다. 낮·저녁·밤에 1명씩, 최소 3명이 필요합니다.",
                        Advise(() => PreValidateAdvisor.WantedOverlap(team, teamName, d, off, members.Count)));
                }
            }
        }

        foreach (var s in staff)
        {
            var wanted = WantedOf(s.Id);

            // 6. 희망 휴무가 월 휴무 상한보다 많다
            if (wanted.Count > maxOff)
            {
                // 직원이 너무 적어 계산식이 음수가 되면 누구에게도 휴무를 줄 수 없다. 이때는 희망 휴무를 지워도 소용없으므로 권고를 붙이지 않는다.
                Add(maxOff < 0
                        ? $"[희망 휴무 초과] '{s.Name}'의 희망 휴무가 {wanted.Count}일인데, 인원이 모자라 누구에게도 휴무를 줄 수 없습니다."
                        : $"[희망 휴무 초과] '{s.Name}'의 희망 휴무가 {wanted.Count}일인데, 휴무를 전 직원에게 고르게 나누면 한 사람당 최대 {maxOff}일입니다.",
                    maxOff < 0 ? null : Advise(() => PreValidateAdvisor.WantedOverMax(s, wanted.Count, maxOff)));
            }

            // 7. 전월 마지막 날 밤 근무 뒤 1일 희망 휴무
            if (wanted.Contains(1) && request.Carryover.TryGetValue(s.Id, out var carry) &&
                carry.Last4DaysShifts.LastOrDefault() == ShiftCodes.Night)
            {
                Add($"[희망 휴무 전날 밤 근무] '{s.Name}'의 전월 마지막 근무가 밤 근무라 1일을 희망 휴무로 둘 수 없습니다(희망 휴무 전날 밤 근무 금지).",
                    Advise(() => PreValidateAdvisor.WantedBeforeNight(s)));
            }

            // 8. 리더의 밤 근무 2일 연속 2번을 넣을 자리
            if (s.Role == NurseRole.Leader && s.MaxConsecutiveDays < 2)
            {
                Add($"[리더 연속 근무일] 리더 '{s.Name}'의 최대 연속 근무일이 {s.MaxConsecutiveDays}일이라 밤 근무 2일 연속을 맡을 수 없습니다. 2일 이상으로 바꿔 주세요.",
                    Advise(() => PreValidateAdvisor.LeaderRun(s)));
            }
            else if (s.Role == NurseRole.Leader)
            {
                var leaderCarry = request.Carryover.GetValueOrDefault(s.Id);
                int firstStart = FirstLeaderNightDay(leaderCarry);
                if (!HasRoomForLeaderNights(days, wanted, firstStart))
                {
                    Add($"[리더 밤 근무 자리 부족] 리더 '{s.Name}'의 {LeaderNightRoomCause(days, wanted, leaderCarry, firstStart)} 때문에 " +
                               "밤 근무 2일 연속 2번, 그 뒤 이틀 휴무, 두 묶음 사이의 낮(D)·M 근무 하루를 넣을 자리가 없습니다.",
                        Advise(() => PreValidateAdvisor.LeaderNightRoom(s, days, wanted, firstStart)));
                }
            }
        }

        return (issues.Count == 0, issues);
    }

    // 휴무 합계가 모자라 휴무 기준을 지킬 수 없다는 사전 점검 결과. 허락한 완화로도 모자란 경우와 완화를 허락하지 않은 경우를 나누어 고칠 방법을 알린다.
    // 직원을 k명 늘리면 부족이 k × (한 달 일수 − 휴무 기준)일만큼 줄어들므로, 이 식으로 꼭 필요한 인원을 계산할 수 있다.
    private static PreValidateIssue OffDayBasisIssue(ScheduleRequest request, int staffCount, int teamCount, bool withAdvice)
    {
        int days = DateTime.DaysInMonth(request.Year, request.Month);
        int weekends = RosterMath.WeekendDays(request.Year, request.Month);
        int basis = weekends + 1;
        int needed = RosterMath.TotalWorkingShifts(request.Year, request.Month, teamCount);
        int total = staffCount * days - needed;
        int shortfall = staffCount * basis - total;
        string facts = $"{request.Month}월은 매일 {teamCount * 3}명(월·금은 M 1명 더)이 일해야 해서 {staffCount}명이 한 달 근무 {needed}회를 나누면 {(total < 0 ? "휴무를 하루도 줄 수 없는데" : $"휴무가 모두 합쳐 {total}일뿐인데")}, " +
                       $"휴무 기준은 한 사람당 {basis}일(토·일 {weekends}일 + 1일)이라 {staffCount * basis}일이 필요합니다{(total < 0 ? string.Empty : $"(부족 {shortfall}일)")}.";
        var advice = PreValidateAdvisor.Run(withAdvice, () => PreValidateAdvisor.OffDayBasis(request, staffCount, basis, shortfall)) ?? [];
        var options = request.Options.Relaxation;
        if (!options.Allowed)
        {
            return new PreValidateIssue($"[휴무 기준 미달] {facts} 직원을 늘리거나, 생성하기 대화상자에서 휴무 기준 완화를 켜거나, 설정에서 휴무 기준 완화를 자동으로 바꿔 주세요.", advice);
        }

        int limit = Math.Clamp(options.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit);
        int midsAllowed = RosterMath.MidShiftDays(request.Year, request.Month);
        int left = shortfall - midsAllowed - staffCount * limit;
        return new PreValidateIssue($"[휴무 기준 완화로도 부족] {facts} 휴무 줄이기(한 사람당 최대 {limit}일)와 M 없애기({midsAllowed}회)를 모두 써도 {left}일이 모자랍니다. " +
               (limit < RelaxationOptions.MaxOffDayLimit ? "직원을 늘리거나 설정의 휴무 줄이기 한도를 늘려 주세요." : "휴무 줄이기 한도가 이미 최대(3일)이므로 직원을 늘려 주세요."), advice);
    }

    /// <summary>팀의 리더가 아닌 직원이 추가 밤 근무자 필요 인원보다 적다는 사전 점검 결과의 짧은 이름.</summary>
    public const string NightStaffShortTitle = "밤 근무 인원 부족";

    /// <summary>
    /// 팀에 사람이 모자라 생기는 사전 점검 결과(팀 인원, 역할 구성, 근무 용량)를 팀마다 돌려준다. 직원 화면이 팀 옆에 표시를 붙이는 데 쓰며,
    /// 새 규칙은 없고 <see cref="PreValidateDetailed"/>가 쓰는 같은 점검이다.
    /// </summary>
    public static List<TeamStaffingIssue> TeamStaffing(ScheduleRequest request)
    {
        int days = DateTime.DaysInMonth(request.Year, request.Month);
        var staff = request.WorkingStaff;
        var teams = request.MonthTeams;
        var (minOff, maxOff) = RelaxationPlanner.OffDayBounds(request);
        return [.. teams.SelectMany(team => StaffingFindings(request, team, teams, staff.Where(s => s.TeamId == team.Id).ToList(), days, minOff, maxOff, withAdvice: false))
            .Select(f => new TeamStaffingIssue(f.TeamId, f.Title, f.Text))];
    }

    // 팀 인원이 3명 미만이면 다른 점검은 의미가 없으므로 그것 하나만 돌려준다. 조언은 문장을 만드는 같은 식에서 계산한다.
    // 연속 근무일 늘리기를 허락했으면(request의 완화) 한도가 4일인 직원은 30일로 세어 필요조건만 점검한다.
    private static List<StaffingFinding> StaffingFindings(ScheduleRequest request, TeamEntity team, IReadOnlyList<TeamEntity> teams, List<StaffMemberEntity> members, int days, int minOff, int maxOff, bool withAdvice)
    {
        List<PreValidateAdvice>? Advise(Func<List<PreValidateAdvice>?> advice) => PreValidateAdvisor.Run(withAdvice, advice);
        bool relaxRun = request.Options.Relaxation.Allowed;
        string teamName = TeamRoster.Label(team, teams);
        var found = new List<StaffingFinding>();

        // 1. 팀 인원: 매일 낮·저녁·밤에 1명씩
        if (members.Count < 3)
        {
            string text = $"[{teamName} 인력 부족] {teamName}에는 간호사가 3명 이상 있어야 합니다(현재 {members.Count}명). 매일 낮(D), 저녁(E), 밤(N)에 1명씩 배정해야 하기 때문입니다." +
                (team.IsDeleted ? DeletedTeamAdvice()
                 : members.Count == 0 ? " 간호사가 없는 팀은 간호사를 이 팀으로 옮기거나, 쓰지 않는 팀이면 삭제해 주세요(지난 근무표는 그대로 남습니다)." : string.Empty);
            found.Add(new StaffingFinding(team.Id, "인력 부족", text, Advise(() => PreValidateAdvisor.TeamMembers(team, teamName, members.Count, 3, note: "다른 팀에서 옮기면 사람이 빠지는 팀에도 3명 이상 남아야 합니다. 직원 화면에서 새로 등록해도 됩니다."))));
            return found;
        }

        // 2. 리더는 저녁 근무를 하지 않는다
        if (members.All(s => s.Role == NurseRole.Leader))
        {
            found.Add(new StaffingFinding(team.Id, "역할 구성",
                $"[{teamName} 역할 구성] {teamName}에 리더만 있습니다. 리더는 저녁(E) 근무를 하지 않으므로 저녁 근무자를 배정할 수 없습니다.",
                Advise(() => PreValidateAdvisor.TeamMembers(team, teamName, 0, 1, nonLeader: true))));
        }

        // 3. 팀 근무 용량: 휴무를 전 직원에게 고르게 나누면 1인당 근무 상한이 정해진다.
        int needed = 3 * days;
        int capacity = PreValidateAdvisor.MemberCapacity(members, days, minOff, relaxRun);
        if (capacity < needed)
        {
            string text = $"[{teamName} 근무 인원 부족] {teamName}에서는 매일 3명씩 한 달 {needed}회 근무해야 하는데, " +
                $"휴무를 전 직원에게 {PreValidateAdvisor.Shown(minOff)}~{PreValidateAdvisor.Shown(maxOff)}일씩 고르게 나누면 {members.Count}명이 최대 {capacity}회만 근무할 수 있습니다. " +
                (team.IsDeleted ? DeletedTeamAdvice() : $"{teamName} 인원을 늘리거나 다른 팀에서 옮겨 주세요.");
            found.Add(new StaffingFinding(team.Id, "근무 인원 부족", text, Advise(() => PreValidateAdvisor.Capacity(request, team, teamName, members, days, needed, minOff))));
        }

        // 4. 밤 근무를 맡을 사람: 리더가 아닌 직원이 추가 밤 근무자 필요 인원보다 적으면 누구를 고르든 밤 근무 7회 제한 때문에 채울 수 없다.
        int leaderCount = members.Count(s => s.Role == NurseRole.Leader);
        int nonLeaderCount = members.Count - leaderCount;
        int nightStaffNeeded = RosterMath.AdditionalNightStaffNeeded(days, leaderCount, minOff);
        if (nonLeaderCount < nightStaffNeeded)
        {
            string text = $"[{teamName} {NightStaffShortTitle}] {teamName} 밤 근무 {days}회" +
                (leaderCount == 0 ? "를 모두 리더가 아닌 간호사가 맡는데, " : $" 중 리더 {leaderCount}명이 맡는 {leaderCount * RosterMath.LeaderNights}회를 빼면 {days - leaderCount * RosterMath.LeaderNights}회가 남는데, ") +
                $"한 사람이 한 달에 밤 근무를 {RosterMath.MaxNightsPerMonth}회까지만 할 수 있고 밤 근무 묶음 사이에 휴무와 근무일이 필요해 리더가 아닌 간호사가 {nightStaffNeeded}명 이상 있어야 합니다(현재 {nonLeaderCount}명). " +
                (team.IsDeleted ? DeletedTeamAdvice() : $"{teamName} 인원을 늘리거나 다른 팀에서 옮겨 주세요.");
            found.Add(new StaffingFinding(team.Id, NightStaffShortTitle, text, Advise(() => NightStaffAdvice(request, team, teamName, nonLeaderCount, leaderCount, days))));
        }

        return found;
    }

    // 밤 근무 인원도 같다: 새로 등록하면 최소 휴무가 늘어 한 사람의 밤 근무 상한이 줄 수 있다.
    private static List<PreValidateAdvice>? NightStaffAdvice(ScheduleRequest request, TeamEntity team, string teamName, int nonLeaderCount, int leaderCount, int days)
    {
        int? add = PreValidateAdvisor.SmallestAdd(request, team.Id, (k, minOff) => nonLeaderCount + k >= RosterMath.AdditionalNightStaffNeeded(days, leaderCount, minOff));
        return add is { } k2 ? PreValidateAdvisor.TeamMembers(team, teamName, nonLeaderCount, nonLeaderCount + k2, nonLeader: true, note: PreValidateAdvisor.MoveNote) : null;
    }

    // 지운 팀으로는 직원을 옮길 수 없다(저장소가 거절한다). 직원의 팀과 마지막 근무 달은 직원 화면에서 바꾼다.
    private static string DeletedTeamAdvice() =>
        " 이 팀은 삭제했지만 이번 달에도 일하는 직원이 있습니다. 직원을 다른 팀으로 옮기거나, 마지막 근무 달을 이번 달보다 앞으로 바꾸거나, " +
        "퇴사를 취소해 팀을 다시 쓸 수 있게 해 주세요(같은 이름의 팀이 있으면 그 팀의 이름을 먼저 바꿔야 합니다).";

    /// <summary>
    /// 전월 이월만 보고 리더의 첫 밤 근무 묶음을 시작할 수 있는 가장 이른 날. 전월 마지막 밤 근무 뒤 휴무만 이어졌으면 낮 근무를 하루 한 뒤에야 시작할 수 있다.
    /// 휴무를 이미 이틀 쉬었으면 1일에 근무하고 2일부터, 하루만 쉬었으면 1일도 쉬어야 하므로 2일에 근무하고 3일부터다.
    /// 전월이 밤 근무 2일 이상 이어진 채 끝났으면 리더는 1일에 밤 근무를 이을 수 없다(리더의 묶음은 1일과 2일이라 연속 4일이 되어 3일 한도를 넘는다).
    /// 1·2일은 휴무이고 3일은 밤 근무 뒤 근무일이어야 하므로 4일부터다. 그 외에는 1일이다.
    /// </summary>
    internal static int FirstLeaderNightDay(PreviousMonthCarryover? carry) => carry switch
    {
        { ConsecutiveNightsAtMonthEnd: >= 2 } => 4,
        { ConsecutiveNightsAtMonthEnd: 0, OffOnlySinceLastNightAtMonthEnd: true } => carry.OffDaysAfterLastNightAtMonthEnd >= 2 ? 2 : 3,
        _ => 1,
    };

    // 사전 점검 문장에 쓸 원인: 희망 휴무가 있으면 그 날짜, 전월 이월 때문에 첫 묶음이 늦어지면 그 사정과 시작할 수 있는 날. 둘 다 없으면 한 달 안에 자리가 모자랄 수 없으므로 빈 문장이 나오지 않는다.
    private static string LeaderNightRoomCause(int days, IReadOnlySet<int> wanted, PreviousMonthCarryover? carry, int firstStart)
    {
        var causes = new List<string>();
        if (wanted.Count > 0)
        {
            causes.Add($"희망 휴무({string.Join(", ", wanted.Order())}일)");
        }

        // 이월이 원인일 때만 전월을 말한다: 희망 휴무만으로도 자리가 없으면 전월이 없어도 같다.
        if (firstStart > 1 && HasRoomForLeaderNights(days, wanted, 1))
        {
            causes.Add(carry is { ConsecutiveNightsAtMonthEnd: >= 2 }
                ? $"전월 말 밤 근무 {carry.ConsecutiveNightsAtMonthEnd}일 연속 뒤 이틀 휴무와 근무일 하루가 먼저 필요해 {firstStart}일부터만 밤 근무를 시작할 수 있는 사정"
                : $"전월 말 밤 근무 뒤 휴무만 이어져 {firstStart}일부터만 밤 근무를 시작할 수 있는 사정");
        }

        return string.Join(", ", causes);
    }

    /// <summary>
    /// 희망 휴무만 보고 리더의 밤 근무 블록(NN, 뒤로 이틀 휴무) 두 개를 겹치지 않게 넣을 수 있는지 확인한다.
    /// 블록은 희망 휴무 날에 둘 수 없고, 블록 바로 다음 날도 희망 휴무이면 안 된다(희망 휴무 전날 밤 근무 금지).
    /// 두 블록 사이에는 이틀 휴무 뒤에 낮 또는 M 근무가 하루 이상 있어야 하므로, 그 근무를 할 수 있는(희망 휴무가 아닌) 날이 필요하다.
    /// <paramref name="firstStart"/>는 첫 블록을 시작할 수 있는 가장 이른 날(전월 이월 때문에 늦어질 수 있다).
    /// </summary>
    internal static bool HasRoomForLeaderNights(int days, IReadOnlySet<int> wanted, int firstStart = 1)
    {
        var starts = new List<int>();
        for (int d = firstStart; d < days; d++)
        {
            if (!wanted.Contains(d) && !wanted.Contains(d + 1) && !wanted.Contains(d + 2))
            {
                starts.Add(d);
            }
        }

        // 두 블록 사이에는 이틀 휴무와 근무일 하루가 필요하다: 근무일은 첫 블록 시작 + 4일부터 두 번째 블록 시작 전날 사이의 희망 휴무가 아닌 날이다.
        return starts.Any(p => starts.Any(q => q >= p + 5 && Enumerable.Range(p + 4, q - p - 4).Any(d => !wanted.Contains(d))));
    }
}

/// <summary>팀 하나에 사람이 모자라다는 사전 점검 결과. <see cref="Title"/>은 짧은 이름, <see cref="Text"/>는 사전 점검 문장 전체다.</summary>
public sealed record TeamStaffingIssue(int TeamId, string Title, string Text);

/// <summary>팀 인원 점검 하나. 문장과 함께, 같은 식에서 계산한 구조화된 고칠 방법을 담는다.</summary>
internal sealed record StaffingFinding(int TeamId, string Title, string Text, List<PreValidateAdvice>? Advice);

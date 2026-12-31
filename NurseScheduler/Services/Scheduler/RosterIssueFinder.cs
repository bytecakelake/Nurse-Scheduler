using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

/// <summary>확인 필요 목록의 항목 하나. 직원과 날짜가 모두 있으면 격자의 칸으로, 직원만 있으면 직원 화면으로 안내한다.</summary>
public sealed record RosterIssue(uint? StaffId, string Name, int? Day, string Text);

/// <summary>
/// 화면의 근무표를 지금의 직원, 팀, 희망 휴무와 견줘 확인할 곳을 모은다. 화면과 상관없는 순수 계산이다.
/// 규칙 검사기의 하드 제약 위반(퇴사한 직원 줄 포함)은 그대로 싣고, 검사기가 보지 않는 것을 더한다:
/// 희망 휴무와 어긋난 근무(희망 휴무를 나중에 입력한 경우 포함), 근무표를 만든 뒤 추가된 직원, 직원이나 팀 정보가 바뀐 것.
/// </summary>
public static class RosterIssueFinder
{
    public const string AddedLaterText = "이 근무표를 만든 뒤 추가한 직원입니다";
    public const string InfoChangedText = "근무표를 만든 뒤 직원 정보나 팀이 바뀌었습니다";

    /// <param name="staff">저장된 모든 직원(퇴사한 직원 포함).</param>
    /// <param name="assignments">화면에 보이는 근무표의 직원별 날짜별 근무(희망 휴무 칸도 휴무로 담은 저장 내용).</param>
    /// <param name="info">그 달 근무표의 부가 정보. 개발 중인 빌드가 저장한 달이면 null이며, 이때는 정보가 바뀌었는지 알 수 없어 알리지 않는다.</param>
    public static List<RosterIssue> Find(
        int year,
        int month,
        IReadOnlyList<StaffMemberEntity> staff,
        IReadOnlyList<TeamEntity> teams,
        IReadOnlyDictionary<uint, Dictionary<int, string>> assignments,
        IReadOnlyCollection<WantedOffEntity> wantedOffs,
        IReadOnlyCollection<ValidationWarning> warnings,
        SavedRosterInfoEntity? info)
    {
        var issues = new List<RosterIssue>();

        // 희망 휴무일의 근무는 아래에서 짧은 말로 한 번만 알린다. 규칙 검사기의 같은 경고까지 넣으면 한 칸이 두 건으로 세인다.
        foreach (var warning in warnings.Where(w => w.IsHardViolation && w.RuleName != RosterValidator.WantedOffRule))
        {
            issues.Add(new RosterIssue(warning.StaffMemberId, warning.StaffName ?? "근무표", warning.Day, warning.Message));
        }

        var wanted = wantedOffs.Select(w => (w.StaffMemberId, w.Day)).ToHashSet();
        foreach (var member in staff.OrderBy(s => s.TeamId).ThenBy(s => s.Role).ThenBy(s => s.Id))
        {
            if (!assignments.TryGetValue(member.Id, out var days))
            {
                continue;
            }

            foreach (var (day, code) in days.OrderBy(pair => pair.Key))
            {
                if (ShiftCodes.IsWorking(code) && wanted.Contains((member.Id, day)))
                {
                    issues.Add(new RosterIssue(member.Id, member.Name, day, $"희망 휴무인데 {code} 근무"));
                }
            }
        }

        // 직원 정보가 바뀌었다는 항목은 바뀐 직원을 이미 이름으로 알린 경우(추가되었거나 퇴사한 직원)에는 더하지 않는다.
        bool membership = warnings.Any(w => w.RuleName == RosterValidator.RetiredStaffRule);
        foreach (var member in StaffRoster.WorkingIn(staff, year, month).Where(s => !assignments.ContainsKey(s.Id)))
        {
            issues.Add(new RosterIssue(member.Id, member.Name, null, AddedLaterText));
            membership = true;
        }

        if (info is not null && !membership && !RosterFingerprint.Matches(info.Fingerprint, year, month, staff, teams))
        {
            issues.Add(new RosterIssue(null, "직원 정보", null, InfoChangedText));
        }

        return issues;
    }

    /// <summary>
    /// 비교 그룹 안에서 근무별 횟수의 가장 큰 차이. 비교 그룹은 엔진이 공정성 목적에 쓰는 것과 같다.
    /// 저장된 근무표에는 추가 밤 근무자 선택이 없으므로 밤 근무는 리더가 아닌 직원 중 그 달에 밤 근무가 1회 이상인 사람을 추가 밤 근무자로 보고,
    /// 같은 팀에서 근속 월수가 같은 사람끼리 비교한다(규칙 검사기의 근속 순서와 같은 기준).
    /// 만드는 중의 중간 결과처럼 추가 밤 근무자 선택을 아는 근무표는 <paramref name="nightWorkers"/>로 그 선택을 넘겨, 엔진의 "보통" 멈춤 검사와 같은 기준으로 잰다.
    /// </summary>
    public static int MaxSpread(
        int year,
        int month,
        IReadOnlyList<StaffMemberEntity> staff,
        IReadOnlyList<TeamEntity> teams,
        IReadOnlyDictionary<uint, Dictionary<int, string>> assignments,
        IReadOnlySet<uint>? nightWorkers = null)
    {
        var shown = staff.Where(s => assignments.ContainsKey(s.Id)).ToList();
        var request = new ScheduleRequest
        {
            Year = year,
            Month = month,
            // 그 달에 일하지 않는 직원도 줄이 있으면 비교에 넣는다.
            StaffMembers = shown.Select(s => new StaffMemberEntity { Id = s.Id, Name = s.Name, Role = s.Role, TeamId = s.TeamId, MaxConsecutiveDays = s.MaxConsecutiveDays, TenureMonths = s.TenureMonths }).ToList(),
            Teams = [.. teams],
            LeaderNightDelegates = nightWorkers?.ToHashSet() ?? shown
                .Where(s => s.Role != NurseRole.Leader && assignments[s.Id].Values.Contains(ShiftCodes.Night))
                .Select(s => s.Id).ToHashSet(),
        };
        return CpSatSchedulerEngine.MaxFairnessSpread(request, assignments);
    }
}

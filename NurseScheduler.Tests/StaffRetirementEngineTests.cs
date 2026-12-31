using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 퇴사한 직원이 근무표 만들기, 사전 점검, 진단, 규칙 검사에서 어떻게 빠지는지, 그리고 이번 달이 마지막 근무 달인 직원이
/// 다음 달 이어 가기에 세어지지 않는지 본다. 풀이 경로나 속도에 기대지 않고 가능·불가능이 정해진 모델만 쓴다.
/// </summary>
public class StaffRetirementEngineTests
{
    private const int December = 202612;
    private const int January = 202701;

    // 직원 번호: 1팀 리더 1, 신규 2, 일반 3~5 / 2팀 리더 6, 신규 7, 일반 8~10. 리더가 아닌 모든 직원이 추가 밤 근무자다.
    private static List<StaffMemberEntity> Staff()
    {
        var staff = new List<StaffMemberEntity>();
        uint id = 1;
        foreach (int team in new[] { 1, 2 })
        {
            for (int k = 0; k < 5; k++)
            {
                var role = k == 0 ? NurseRole.Leader : k == 1 ? NurseRole.Newbie : NurseRole.General;
                staff.Add(new StaffMemberEntity { TenureMonths = 24, Id = id++, Name = $"{team}팀-{k}", Role = role, TeamId = team, TeamDisplayName = $"{team}팀", MaxConsecutiveDays = 4 });
            }
        }

        return staff;
    }

    private static ScheduleRequest Request(List<StaffMemberEntity> staff, int year, int month) => new()
    {
        Year = year,
        Month = month,
        StaffMembers = staff,
        Teams = [new TeamEntity { Id = 1, Name = "1팀" }, new TeamEntity { Id = 2, Name = "2팀" }],
        LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
        Options = new GenerationOptions { Workers = 1, FixedSeed = 7, FairnessBudget = 0.05 },
    };

    private static StaffMemberEntity Member(List<StaffMemberEntity> staff, uint id) => staff.Single(s => s.Id == id);

    private static bool CanBeSolved(ScheduleRequest request, int lookaheadDays, params (uint Staff, int Day, string Shift)[] pins)
    {
        var built = RosterModel.Build(request, diagnosticMode: false, lookaheadDays);
        foreach (var (staff, day, shift) in pins)
        {
            built.Model.Add(built.X[(staff, day, shift)] == 1);
        }

        var status = new CpSolver { StringParameters = "num_workers:1 stop_after_first_solution:true random_seed:1" }.Solve(built.Model);
        Assert.True(status is CpSolverStatus.Feasible or CpSolverStatus.Optimal or CpSolverStatus.Infeasible, status.ToString());
        return status != CpSolverStatus.Infeasible;
    }

    // ── 다음 달 이어 가기: 이번 달이 마지막 근무 달인 직원은 세지 않는다 ─────────────────────

    // 12월에 1팀 일반 두 명이 그만두면 1월 1~5일에는 1팀에 셋(리더, 신규, 일반 하나)만 남는다.
    // 셋이 낮·저녁·밤을 매일 맡으면 5일 연속 근무라 4일 한도를 넘으므로 1월을 이어 갈 수 없다.
    // 이 직원들을 1월에도 일할 사람으로 세면 다섯 명이라 이어 갈 수 있다고 잘못 확인한다.
    [Fact]
    public void Lookahead_DoesNotCountPeopleWhoseLastMonthIsTheOneBeingGenerated()
    {
        var staff = Staff();
        var request = Request(staff, 2026, 12);
        Member(staff, 4).LastWorkMonth = December;
        Member(staff, 5).LastWorkMonth = December;

        Assert.True(CanBeSolved(request, lookaheadDays: 0)); // 12월은 이 둘이 일하므로 만들 수 있다.
        Assert.False(CanBeSolved(request, CpSatSolverSettings.LookaheadDays)); // 1월 첫 5일은 1팀 셋으로는 이어 갈 수 없다.

        Member(staff, 4).LastWorkMonth = January; // 한 달 더 일하면 1월에도 센다.
        Member(staff, 5).LastWorkMonth = January;
        Assert.True(CanBeSolved(request, CpSatSolverSettings.LookaheadDays));

        Member(staff, 4).LastWorkMonth = null;
        Member(staff, 5).LastWorkMonth = null;
        Assert.True(CanBeSolved(request, CpSatSolverSettings.LookaheadDays));
    }

    [Fact]
    public void Lookahead_OneWhoLeavesStillLeavesEnoughOnTheTeam()
    {
        var staff = Staff();
        var request = Request(staff, 2026, 12);
        Member(staff, 4).LastWorkMonth = December;

        Assert.True(CanBeSolved(request, CpSatSolverSettings.LookaheadDays)); // 1팀 넷이면 하루 셋이 일하고 하나가 쉰다.
    }

    [Fact]
    public void Lookahead_LeaversAreOffInTheNextMonthStart_AndNobodyElseIsPinnedOff()
    {
        var staff = Staff();
        var request = Request(staff, 2026, 12);
        Member(staff, 4).LastWorkMonth = December;

        // 1월 1일(12월 31일 + 1)에 그만둔 사람이 일하는 근무표는 없다.
        foreach (string shift in ShiftCodes.WorkingShifts)
        {
            Assert.False(CanBeSolved(request, CpSatSolverSettings.LookaheadDays, (4, 31 + 1, shift)));
        }

        Assert.True(CanBeSolved(request, CpSatSolverSettings.LookaheadDays, (4, 31 + 1, ShiftCodes.Off)));
        Assert.True(CanBeSolved(request, CpSatSolverSettings.LookaheadDays, (3, 31 + 1, ShiftCodes.Day)));
        Assert.True(CanBeSolved(request, CpSatSolverSettings.LookaheadDays, (4, 31, ShiftCodes.Day))); // 12월 마지막 날 근무는 그대로 할 수 있다.
    }

    // 다음 달 희망 휴무는 그 달에 일할 사람의 것만 쓴다. 그만두는 사람의 1월 1일 희망 휴무가 12월 31일 밤 근무를 막으면 안 된다.
    [Fact]
    public void Lookahead_IgnoresTheNextMonthWantedOffOfSomeoneWhoLeaves_ButKeepsItForSomeoneWhoStays()
    {
        var staff = Staff();
        var request = Request(staff, 2026, 12);
        request.WantedRequests = [new WantedOffEntity { StaffMemberId = 4, Year = 2027, Month = 1, Day = 1 }];

        Assert.False(CanBeSolved(request, CpSatSolverSettings.LookaheadDays, (4, 31, ShiftCodes.Night))); // 이어서 일하면 희망 휴무 전날 밤 근무 금지.

        Member(staff, 4).LastWorkMonth = December;
        Assert.True(CanBeSolved(request, CpSatSolverSettings.LookaheadDays, (4, 31, ShiftCodes.Night)));
    }

    [Fact]
    public void Generate_SaysNextMonthIsNotGuaranteed_WhenTheLeaversWereNeededForIt()
    {
        var staff = Staff();
        Member(staff, 4).LastWorkMonth = December;
        Member(staff, 5).LastWorkMonth = December;
        var request = Request(staff, 2026, 12);

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.True(result.NextMonthNotGuaranteed);
        Assert.Empty(result.Warnings);
        Assert.Equal(staff.Select(s => s.Id).Order(), result.Assignments.Keys.Order()); // 12월에는 둘 다 일한다.
    }

    [Fact]
    public void Generate_GuaranteesNextMonth_WhenTheSameLeaversStayOneMoreMonth()
    {
        var staff = Staff();
        Member(staff, 4).LastWorkMonth = January;
        Member(staff, 5).LastWorkMonth = January;

        var result = new CpSatSchedulerEngine().GenerateSchedule(Request(staff, 2026, 12));

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.False(result.NextMonthNotGuaranteed);
    }

    // ── 퇴사한 직원은 이번 달 근무표에 들어가지 않는다 ────────────────────────────────

    [Fact]
    public void Generate_LeavesOutWhoNoLongerWorks_AndKeepsWhoWorksThroughThisMonth()
    {
        var staff = Staff();
        staff.Add(new StaffMemberEntity { TenureMonths = 24, Id = 11, Name = "그만둔간호사", Role = NurseRole.General, TeamId = 1, TeamDisplayName = "1팀", LastWorkMonth = 202601 });
        Member(staff, 5).LastWorkMonth = 202602; // 이번 달까지 일한다.
        var request = Request(staff, 2026, 2);
        request.LeaderNightDelegates.Add(11);
        request.WantedRequests = [new WantedOffEntity { StaffMemberId = 11, Year = 2026, Month = 2, Day = 5 }];

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.IsFeasible, string.Join("\n", result.DiagnosticBottlenecks));
        Assert.DoesNotContain(11u, result.Assignments.Keys);
        Assert.Contains(5u, result.Assignments.Keys);
        Assert.Equal(10, result.Assignments.Count);
        Assert.Empty(result.Warnings);

        // 하루 인원은 팀 수 × 3명(+ 월·금 M)이고, 그만둔 사람은 한 칸도 차지하지 않는다.
        for (int day = 1; day <= 28; day++)
        {
            int working = result.Assignments.Values.Count(days => ShiftCodes.IsWorking(days[day]));
            bool mid = new DateTime(2026, 2, day).DayOfWeek is DayOfWeek.Monday or DayOfWeek.Friday;
            Assert.Equal(6 + (mid ? 1 : 0), working);
        }
    }

    [Fact]
    public void Model_WithLeaversMixedIn_IsTheSameSizeAsWithoutThemInTheList()
    {
        var clean = Staff();
        var mixed = Staff();
        mixed.Add(new StaffMemberEntity { TenureMonths = 24, Id = 11, Name = "그만둔간호사", Role = NurseRole.Leader, TeamId = 1, TeamDisplayName = "1팀", LastWorkMonth = 202601 });
        var cleanRequest = Request(clean, 2026, 2);
        var mixedRequest = Request(mixed, 2026, 2);

        var cleanModel = RosterModel.Build(cleanRequest, diagnosticMode: false, CpSatSolverSettings.LookaheadDays).Model.Model;
        var mixedModel = RosterModel.Build(mixedRequest, diagnosticMode: false, CpSatSolverSettings.LookaheadDays).Model.Model;

        Assert.Equal((cleanModel.Variables.Count, cleanModel.Constraints.Count), (mixedModel.Variables.Count, mixedModel.Constraints.Count));
        Assert.Equal(clean.Select(s => s.Id), mixedRequest.WorkingStaff.Select(s => s.Id));
    }

    // ── 사전 점검 ──────────────────────────────────────────────────────────

    [Fact]
    public void PreCheck_DoesNotCountWhoNoLongerWorks_ButCountsWhoWorksThroughThisMonth()
    {
        var staff = Staff().Where(s => s.TeamId == 1 && s.Id <= 3).ToList(); // 1팀 리더, 신규, 일반 하나: 정확히 3명
        var request = Request(staff, 2026, 5);
        request.Teams = [new TeamEntity { Id = 1, Name = "1팀" }];
        Assert.DoesNotContain(InfeasibilityDiagnostics.PreValidate(request).Issues, issue => issue.Contains("인력 부족"));

        Member(staff, 3).LastWorkMonth = 202605; // 이번 달까지 일하므로 그대로 센다.
        Assert.DoesNotContain(InfeasibilityDiagnostics.PreValidate(request).Issues, issue => issue.Contains("인력 부족"));

        Member(staff, 3).LastWorkMonth = 202604; // 지난달까지 일했으므로 이번 달 인원이 둘뿐이다.
        var issues = InfeasibilityDiagnostics.PreValidate(request).Issues;
        Assert.Contains(issues, issue => issue.StartsWith("[1팀 인력 부족]") && issue.Contains("현재 2명"));
    }

    [Fact]
    public void PreCheck_OfARosterWithLeaversMixedIn_IsTheSameAsWithoutThem()
    {
        var clean = Staff();
        var mixed = Staff();
        mixed.Add(new StaffMemberEntity { TenureMonths = 24, Id = 11, Name = "그만둔간호사", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 2, LastWorkMonth = 202601 });
        var cleanRequest = Request(clean, 2026, 5);
        var mixedRequest = Request(mixed, 2026, 5);
        mixedRequest.WantedRequests = [.. Enumerable.Range(1, 20).Select(d => new WantedOffEntity { StaffMemberId = 11, Year = 2026, Month = 5, Day = d })];

        var (cleanValid, cleanIssues) = InfeasibilityDiagnostics.PreValidate(cleanRequest);
        var (mixedValid, mixedIssues) = InfeasibilityDiagnostics.PreValidate(mixedRequest);
        Assert.Equal(cleanValid, mixedValid);
        Assert.Equal(cleanIssues, mixedIssues);
    }

    // 팀의 마지막 리더가 그만두면 밤 근무를 추가 밤 근무자만 맡아야 하는데, 선택하지 않았다면 사전 점검이 팀 이름을 대며 알린다.
    [Fact]
    public void PreCheck_ExplainsATeamWhoseLastLeaderLeft()
    {
        var staff = Staff();
        var request = Request(staff, 2026, 5);
        request.LeaderNightDelegates = staff.Where(s => s.TeamId == 2 && s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(); // 1팀 추가 밤 근무자 없음
        Assert.Contains(InfeasibilityDiagnostics.PreValidate(request).Issues, issue => issue.StartsWith("[1팀 추가 밤 근무자 없음]") && issue.Contains("리더가 맡는 4회"));

        Member(staff, 1).LastWorkMonth = 202604; // 1팀 리더가 지난달까지 일했다.
        var issues = InfeasibilityDiagnostics.PreValidate(request).Issues;

        Assert.Contains(issues, issue => issue.StartsWith("[1팀 추가 밤 근무자 없음]") && issue.Contains("리더가 맡는 0회") && issue.Contains("31회가 남습니다"));
    }

    [Fact]
    public void PreCheck_NamesATeamWhoseEveryoneLeft()
    {
        var staff = Staff();
        foreach (var member in staff.Where(s => s.TeamId == 1))
        {
            member.LastWorkMonth = 202604;
        }

        var issues = InfeasibilityDiagnostics.PreValidate(Request(staff, 2026, 5)).Issues;

        Assert.Contains(issues, issue => issue.StartsWith("[1팀 인력 부족]") && issue.Contains("현재 0명"));
    }

    // ── 진단 ────────────────────────────────────────────────────────────────

    [Fact]
    public void Diagnostics_NeverNameSomeoneWhoNoLongerWorks()
    {
        var staff = Staff();
        staff.Add(new StaffMemberEntity { TenureMonths = 24, Id = 11, Name = "그만둔간호사", Role = NurseRole.General, TeamId = 1, TeamDisplayName = "1팀", LastWorkMonth = 202604 });
        var request = Request(staff, 2026, 5);
        request.WantedRequests =
        [
            .. staff.Where(s => s.Id <= 6).Select(s => new WantedOffEntity { StaffMemberId = s.Id, Year = 2026, Month = 5, Day = 12 }),
            new WantedOffEntity { StaffMemberId = 11, Year = 2026, Month = 5, Day = 12 },
        ];

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.False(result.IsFeasible);
        Assert.Contains(result.DiagnosticBottlenecks, line => line.Contains("12일"));
        Assert.DoesNotContain(result.DiagnosticBottlenecks, line => line.Contains("그만둔간호사"));
    }

    [Fact]
    public void ConflictSearch_NeverNamesSomeoneWhoNoLongerWorks()
    {
        var staff = Staff();
        staff.Add(new StaffMemberEntity { TenureMonths = 24, Id = 11, Name = "그만둔간호사", Role = NurseRole.General, TeamId = 1, TeamDisplayName = "1팀", LastWorkMonth = 202604 });
        var request = Request(staff, 2026, 5);
        request.WantedRequests = [.. staff.Where(s => s.TeamId == 1).Select(s => new WantedOffEntity { StaffMemberId = s.Id, Year = 2026, Month = 5, Day = 12 })];

        var lines = CpSatSchedulerEngine.FindConflicts(request, CancellationToken.None);

        Assert.Contains(lines, line => line.Contains("희망 휴무(12일)"));
        Assert.DoesNotContain(lines, line => line.Contains("그만둔간호사"));
    }

    // ── 규칙 검사기 ─────────────────────────────────────────────────────────

    private static (List<StaffMemberEntity> Staff, Dictionary<uint, Dictionary<int, string>> Roster, HashSet<uint> Delegates) FebruaryRoster()
    {
        var staff = Staff();
        var request = Request(staff, 2026, 2);
        var result = new CpSatSchedulerEngine().GenerateSchedule(request);
        Assert.True(result.IsFeasible, result.ErrorMessage);
        return (staff, result.Assignments, request.LeaderNightDelegates);
    }

    [Fact]
    public void Validator_SavedRosterOfAMonthBeforeTheRetirement_ShowsNoWarning()
    {
        var (staff, roster, delegates) = FebruaryRoster();
        Member(staff, 4).LastWorkMonth = 202602; // 2월까지 일했다.
        Member(staff, 5).LastWorkMonth = 202612; // 멀리 뒤의 달까지.

        var warnings = RosterValidator.ValidateRoster(2026, 2, staff, roster, RosterRuleSet.Current, [], delegates);

        Assert.Empty(warnings);
    }

    [Fact]
    public void Validator_SavedRosterOfAMonthAfterTheRetirement_NamesThePersonWithoutInventingOtherViolations()
    {
        var (staff, roster, delegates) = FebruaryRoster();
        Member(staff, 4).LastWorkMonth = 202601; // 퇴사를 나중에 1월까지로 입력했다.

        var warnings = RosterValidator.ValidateRoster(2026, 2, staff, roster, RosterRuleSet.Current, [], delegates);

        var warning = Assert.Single(warnings); // 그 직원의 줄도 근무표에 남아 있으므로 팀 인원 같은 다른 위반이 가짜로 생기지 않는다.
        Assert.Equal(4u, warning.StaffMemberId);
        Assert.Equal("1팀-3", warning.StaffName);
        Assert.Equal("퇴사한 직원", warning.RuleName);
        Assert.True(warning.IsHardViolation);
        Assert.Equal("'1팀-3'은(는) 2026년 2월에는 퇴사한 직원입니다(마지막 근무 달: 2026년 1월). 저장된 근무표에는 이 직원의 근무가 남아 있으니 새로 만들어 다시 맞춰 주세요.", warning.Message);
        Assert.DoesNotContain("1팀-3", warning.RuleName);
    }

    [Fact]
    public void Validator_ARosterWithoutARowForSomeoneWhoNoLongerWorks_RaisesNothing()
    {
        var staff = Staff();
        var request = Request(staff, 2026, 2);
        staff.Add(new StaffMemberEntity { TenureMonths = 24, Id = 11, Name = "그만둔간호사", Role = NurseRole.General, TeamId = 1, TeamDisplayName = "1팀", LastWorkMonth = 202601 });
        var result = new CpSatSchedulerEngine().GenerateSchedule(request);
        Assert.True(result.IsFeasible, result.ErrorMessage);

        var warnings = RosterValidator.ValidateRoster(2026, 2, staff, result.Assignments, RosterRuleSet.Current, [], request.LeaderNightDelegates);

        Assert.Empty(warnings);
    }
}

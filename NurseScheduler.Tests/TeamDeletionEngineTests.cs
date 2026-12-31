using System;
using System.Collections.Generic;
using System.Linq;
using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 지운 팀이 달마다 어떻게 세어지는지: 새 근무표에서는 빠지고, 그 팀 직원이 일하는 동안에는 규칙을 그대로 받으며,
/// 다음 달 미리 보기와 사전 점검, 규칙 검사에서도 같은 답을 쓴다. 풀이 경로나 속도에 기대지 않는다.
/// </summary>
public class TeamDeletionEngineTests
{
    private static readonly string[] Names = ["내과", "외과", "소아과", "소아과"];

    private static TeamEntity Team(int id, bool deleted = false) => new() { Id = id, Name = Names[id - 1], IsDeleted = deleted };

    // 팀마다 리더 1명, 신규 1명, 나머지 일반. 번호는 팀 순서대로 이어지고 팀 3의 직원만 마지막 근무 달을 갖는다.
    private static List<StaffMemberEntity> Staff(int teamCount, int perTeam, int? lastWorkOfThird = null)
    {
        var staff = new List<StaffMemberEntity>();
        uint id = 1;
        for (int team = 1; team <= teamCount; team++)
        {
            for (int k = 0; k < perTeam; k++)
            {
                staff.Add(new StaffMemberEntity
                {
                    Id = id++,
                    TenureMonths = 24,
                    Name = $"{Names[team - 1]}직원{team}-{k}",
                    Role = k == 0 ? NurseRole.Leader : k == 1 ? NurseRole.Newbie : NurseRole.General,
                    TeamId = team,
                    TeamDisplayName = Names[team - 1],
                    LastWorkMonth = team == 3 ? lastWorkOfThird : null,
                });
            }
        }

        return staff;
    }

    private static ScheduleRequest Request(int year, int month, List<StaffMemberEntity> staff, params TeamEntity[] teams) => new()
    {
        Year = year,
        Month = month,
        StaffMembers = staff,
        Teams = [.. teams],
        LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
        Options = new GenerationOptions { Workers = 1, FixedSeed = 11, FairnessBudget = 0.05 },
    };

    // 엔진과 RosterValidator의 코드를 쓰지 않는 검사: 그 팀 직원 중 낮·저녁·밤이 매일 정확히 1명.
    private static void AssertTeamsStaffedEveryDay(ScheduleResult result, IReadOnlyCollection<StaffMemberEntity> staff, IEnumerable<int> teamIds)
    {
        foreach (int teamId in teamIds)
        {
            var members = staff.Where(s => s.TeamId == teamId).ToList();
            for (int day = 1; day <= result.DaysInMonth; day++)
            {
                foreach (string shift in new[] { "D", "E", "N" })
                {
                    Assert.Equal(1, members.Count(s => result.Assignments[s.Id][day] == shift));
                }
            }
        }
    }

    // ── StaffRoster.TeamsIn ────────────────────────────────────────────────

    [Fact]
    public void TeamsIn_KeepsEveryTeamThatIsNotDeleted_AndADeletedTeamOnlyWhileItsPeopleWork()
    {
        var teams = new List<TeamEntity> { Team(1), Team(2), Team(3, deleted: true) };
        var staff = new List<StaffMemberEntity>
        {
            new() { Id = 1, Name = "가", TeamId = 1 },
            new() { Id = 2, Name = "나", TeamId = 3, LastWorkMonth = 202612 },
            new() { Id = 3, Name = "다", TeamId = 3, LastWorkMonth = 202610 },
        };

        Assert.Equal([1, 2, 3], StaffRoster.TeamsIn(teams, staff, 2026, 10).Select(t => t.Id)); // 팀 2는 아무도 없어도 지우지 않았으므로 남는다.
        Assert.Equal([1, 2, 3], StaffRoster.TeamsIn(teams, staff, 2026, 12).Select(t => t.Id)); // 나는 12월까지 일한다.
        Assert.Equal([1, 2], StaffRoster.TeamsIn(teams, staff, 2027, 1).Select(t => t.Id)); // 1월에는 지운 팀에 일하는 사람이 없다.
        Assert.Equal([1, 2], StaffRoster.TeamsIn(teams, [], 2026, 5).Select(t => t.Id));
    }

    [Fact]
    public void TeamsIn_KeepsANotDeletedTeamNobodyWorksIn_SoItBlocksInsteadOfBeingSkipped()
    {
        var teams = new List<TeamEntity> { Team(1), Team(2) };
        var staff = new List<StaffMemberEntity> { new() { Id = 1, Name = "가", TeamId = 1 }, new() { Id = 2, Name = "나", TeamId = 2, LastWorkMonth = 202601 } };

        Assert.Equal([1, 2], StaffRoster.TeamsIn(teams, staff, 2026, 5).Select(t => t.Id));
    }

    [Fact]
    public void TeamsIn_DoesNotChangeTheOrderOrTheGivenList()
    {
        var teams = new List<TeamEntity> { Team(3, deleted: true), Team(1), Team(2) };

        var result = StaffRoster.TeamsIn(teams, [], 2026, 5);

        Assert.Equal([1, 2], result.Select(t => t.Id));
        Assert.Equal(3, teams.Count);
    }

    // ── 새 근무표 ──────────────────────────────────────────────────────────

    [Fact]
    public void Generate_ADeletedTeamNobodyWorksIn_IsLeftOutOfTheRoster()
    {
        var staff = Staff(3, 5, lastWorkOfThird: 202601);
        var request = Request(2026, 2, staff, Team(1), Team(2), Team(3, deleted: true));

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Null(result.Error);
        Assert.Empty(result.Warnings);
        Assert.Equal([1, 2], request.MonthTeams.Select(t => t.Id));
        Assert.Equal(10, result.Assignments.Count);
        Assert.DoesNotContain(result.Assignments.Keys, id => staff.Single(s => s.Id == id).TeamId == 3);
        AssertTeamsStaffedEveryDay(result, staff, [1, 2]);
    }

    // 지운 팀이어도 그 팀 직원이 그 달에 일하면 그 팀의 규칙을 그대로 받는다: 매일 낮·저녁·밤 1명씩.
    [Fact]
    public void Generate_ADeletedTeamWhosePeopleStillWork_KeepsEveryDailyRuleOfATeam()
    {
        var staff = Staff(3, 5, lastWorkOfThird: 202602);
        var request = Request(2026, 2, staff, Team(1), Team(2), Team(3, deleted: true));

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Empty(result.Warnings);
        Assert.Equal([1, 2, 3], request.MonthTeams.Select(t => t.Id));
        Assert.Equal(15, result.Assignments.Count);
        AssertTeamsStaffedEveryDay(result, staff, [1, 2, 3]);
    }

    [Fact]
    public void Generate_ADeletedTeamThatEndsWithTheMonth_IsStillCheckedByTheValidatorAsATeam()
    {
        var staff = Staff(3, 5, lastWorkOfThird: 202602);
        var teams = new[] { Team(1), Team(2), Team(3, deleted: true) };
        var result = new CpSatSchedulerEngine().GenerateSchedule(Request(2026, 2, staff, teams));
        Assert.True(result.IsFeasible, result.ErrorMessage);
        var thirdNight = staff.Where(s => s.TeamId == 3).First(s => result.Assignments[s.Id][5] == "N");
        result.Assignments[thirdNight.Id][5] = "OFF";

        var warnings = RosterValidator.ValidateRoster(2026, 2, staff, result.Assignments, RosterRuleSet.Current, null, null, null, teams);

        var broken = Assert.Single(warnings, w => w.RuleName == "팀 일일 근무 인원");
        Assert.Equal(5, broken.Day);
        Assert.Contains("소아과", broken.Message);
        Assert.Contains("밤 0명", broken.Message);
    }

    // 지운 팀의 직원이 둘뿐이어도 그 달에 일하면 그 팀에는 매일 3명이 필요하므로 사전 점검이 팀 이름을 대며 알린다.
    [Fact]
    public void PreCheck_ADeletedTeamWithTooFewWorkingPeople_StillBlocksByName()
    {
        var staff = Staff(3, 5);
        foreach (var member in staff.Where(s => s.TeamId == 3))
        {
            member.LastWorkMonth = member.Id <= 13 ? 202601 : 202602; // 셋은 1월에 그만두고 둘만 2월까지 일한다.
        }

        var request = Request(2026, 2, staff, Team(1), Team(2), Team(3, deleted: true));

        var (isValid, issues) = InfeasibilityDiagnostics.PreValidate(request);
        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.False(isValid);
        Assert.Contains(issues, issue => issue.Contains("[소아과 인력 부족]") && issue.Contains("현재 2명"));
        Assert.True(result.PreCheckFailed);
        Assert.False(result.IsFeasible);
    }

    [Fact]
    public void PreCheck_ADeletedTeamNobodyWorksIn_DoesNotBlock()
    {
        var staff = Staff(3, 5, lastWorkOfThird: 202601);

        var (isValid, issues) = InfeasibilityDiagnostics.PreValidate(Request(2026, 2, staff, Team(1), Team(2), Team(3, deleted: true)));

        Assert.True(isValid, string.Join("\n", issues));
    }

    // 지우지 않은 팀은 일하는 사람이 없어도 건너뛰지 않고 지금처럼 막는다. 이제 그 팀을 지울 수 있다고 알린다.
    [Fact]
    public void PreCheck_ANotDeletedTeamNobodyWorksIn_BlocksAndSuggestsDeletingIt()
    {
        var staff = Staff(3, 5, lastWorkOfThird: 202601);
        var request = Request(2026, 2, staff, Team(1), Team(2), Team(3));

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.PreCheckFailed);
        var issue = Assert.Single(result.DiagnosticBottlenecks);
        Assert.Contains("[소아과 인력 부족]", issue);
        Assert.Contains("쓰지 않는 팀이면 삭제해 주세요", issue);
        Assert.Contains("지난 근무표는 그대로 남습니다", issue);
    }

    // 같은 이름의 팀(소아과)이 둘: 하나는 지웠지만 직원 둘이 이번 달에도 일하고, 하나는 새로 만든 팀이다.
    private static (ScheduleRequest Request, TeamEntity Deleted, TeamEntity Live) SameNamePair(int month = 2)
    {
        var staff = Staff(4, 5);
        foreach (var member in staff.Where(s => s.TeamId == 3))
        {
            member.LastWorkMonth = member.Id <= 13 ? 202601 : 202602; // 셋은 1월에 그만두고 둘만 2월까지 일한다.
        }

        var deleted = Team(3, deleted: true);
        var live = Team(4);
        return (Request(2026, month, staff, Team(1), Team(2), deleted, live), deleted, live);
    }

    [Fact]
    public void Label_AddsTheDeletedMarkOnlyWhenAnotherTeamOfTheListHasTheSameName()
    {
        var (request, deleted, live) = SameNamePair();
        var monthTeams = request.MonthTeams;

        Assert.Equal("소아과(삭제한 팀)", TeamRoster.Label(deleted, monthTeams));
        Assert.Equal("소아과", TeamRoster.Label(live, monthTeams));
        Assert.Equal("내과", TeamRoster.Label(Team(1), monthTeams));
        Assert.Equal("소아과", TeamRoster.Label(deleted, [Team(1), deleted]));
    }

    [Fact]
    public void PreCheck_TwoTeamsOfTheSameName_TellTheDeletedOneApart()
    {
        var (request, _, _) = SameNamePair();

        var (isValid, issues) = InfeasibilityDiagnostics.PreValidate(request);

        Assert.False(isValid);
        Assert.Contains(issues, issue => issue.StartsWith("[소아과(삭제한 팀) 인력 부족] 소아과(삭제한 팀)에는") && issue.Contains("현재 2명"));
        Assert.DoesNotContain(issues, issue => issue.Contains("[소아과 "));
    }

    [Fact]
    public void Validator_TwoTeamsOfTheSameName_TellTheDeletedOneApart()
    {
        var staff = Staff(4, 5);
        foreach (var member in staff.Where(s => s.TeamId == 3))
        {
            member.LastWorkMonth = 202602;
        }

        var teams = new[] { Team(1), Team(2), Team(3, deleted: true), Team(4) };
        var assignments = staff.ToDictionary(s => s.Id, _ => Enumerable.Range(1, 28).ToDictionary(d => d, _ => "OFF"));
        assignments[staff.First(s => s.TeamId == 3).Id][1] = "D";
        assignments[staff.First(s => s.TeamId == 4).Id][1] = "D";

        var warnings = RosterValidator.ValidateRoster(2026, 2, staff, assignments, RosterRuleSet.Current, null, null, null, teams);

        var deletedTeamDay = warnings.Where(w => w.RuleName == "팀 일일 근무 인원" && w.Day == 1).Select(w => w.Message).ToList();
        Assert.Contains(deletedTeamDay, m => m.Contains("1일 소아과(삭제한 팀) 근무 인원"));
        Assert.Contains(deletedTeamDay, m => m.Contains("1일 소아과 근무 인원"));
    }

    [Fact]
    public void Validator_NewbiesOfTwoTeamsOfTheSameName_TellTheDeletedOneApart()
    {
        var staff = Staff(4, 5);
        foreach (var member in staff.Where(s => s.TeamId == 3))
        {
            member.LastWorkMonth = 202602;
        }

        var teams = new[] { Team(1), Team(2), Team(3, deleted: true), Team(4) };
        var assignments = staff.ToDictionary(s => s.Id, _ => Enumerable.Range(1, 28).ToDictionary(d => d, _ => "OFF"));
        assignments[staff.First(s => s.TeamId == 3 && s.Role == NurseRole.Newbie).Id][1] = "D";
        assignments[staff.First(s => s.TeamId == 4 && s.Role == NurseRole.Newbie).Id][1] = "D";

        var warnings = RosterValidator.ValidateRoster(2026, 2, staff, assignments, RosterRuleSet.Current, null, null, null, teams);

        var message = Assert.Single(warnings, w => w.RuleName == "서로 다른 팀 신규 간호사 같은 근무 금지").Message;
        Assert.Contains("소아과(삭제한 팀) '", message);
        Assert.Contains(", 소아과 '", message);
    }

    // 지운 팀으로는 직원을 옮길 수 없으므로 "이 팀으로 옮기라"는 안내를 하지 않는다. 안내한 해결 방법은 저장소에서 실제로 되어야 한다(TeamDeletionStorageTests).
    [Fact]
    public void PreCheck_ADeletedTeamWithTooFewWorkingPeople_DoesNotSuggestMovingPeopleIntoIt()
    {
        var (request, _, _) = SameNamePair();

        var issue = Assert.Single(InfeasibilityDiagnostics.PreValidate(request).Issues, i => i.StartsWith("[소아과(삭제한 팀)"));

        Assert.Contains("이 팀은 삭제했지만 이번 달에도 일하는 직원이 있습니다", issue);
        Assert.Contains("다른 팀으로 옮기거나", issue);
        Assert.Contains("마지막 근무 달을 이번 달보다 앞으로", issue);
        Assert.Contains("퇴사를 취소해", issue);
        Assert.DoesNotContain("이 팀으로 옮기거나", issue);
        Assert.DoesNotContain("다른 팀에서 옮겨", issue);
    }

    // 매일 3명 근무에 못 미치지만 3명 이상인 지운 팀(연속 근무 제한으로 근무량이 모자람)도 같은 안내를 받는다.
    [Fact]
    public void PreCheck_ADeletedTeamWithoutEnoughCapacity_GetsTheSameAdvice()
    {
        var staff = Staff(3, 3);
        foreach (var member in staff.Where(s => s.TeamId == 3))
        {
            member.LastWorkMonth = 202602;
            member.MaxConsecutiveDays = 1;
        }

        var (_, issues) = InfeasibilityDiagnostics.PreValidate(Request(2026, 2, staff, Team(1), Team(2), Team(3, deleted: true)));

        var issue = Assert.Single(issues, i => i.StartsWith("[소아과 근무 인원 부족]"));
        Assert.Contains("이 팀은 삭제했지만 이번 달에도 일하는 직원이 있습니다", issue);
        Assert.DoesNotContain("다른 팀에서 옮겨", issue);
    }

    // ── 공정성 허용치 ──────────────────────────────────────────────────────

    // 일하는 직원이 없는 지운 팀을 세면 필요한 근무가 늘어 허용치가 31로 커지고, 일찍 멈춰도 공정성을 잃지 않는다는 약속이 깨진다.
    [Fact]
    public void FairnessSafeGap_UsesOnlyTheTeamsOfTheMonth()
    {
        var staff = Staff(3, 6, lastWorkOfThird: 202512);
        var withDeleted = Request(2026, 1, staff, Team(1), Team(2), Team(3, deleted: true));
        var without = Request(2026, 1, staff, Team(1), Team(2));

        Assert.Equal(12, withDeleted.WorkingStaff.Count);
        Assert.Equal(CpSatSchedulerEngine.FairnessSafeGap(without), CpSatSchedulerEngine.FairnessSafeGap(withDeleted));
        Assert.Equal(19, CpSatSchedulerEngine.FairnessSafeGap(withDeleted));
    }

    // ── 다음 달 미리 보기 ──────────────────────────────────────────────────

    private static (CpSolverStatus Status, RosterModel Model, CpSolver Solver) SolveWithLookahead(ScheduleRequest request)
    {
        var built = RosterModel.Build(request, diagnosticMode: false, lookaheadDays: 5);
        var solver = new CpSolver { StringParameters = "num_workers:1 stop_after_first_solution:true random_seed:3" };
        return (solver.Solve(built.Model), built, solver);
    }

    private static string ShiftOn(RosterModel built, CpSolver solver, uint staffId, int day) =>
        ShiftCodes.AllShifts.Single(shift => solver.BooleanValue(built.X[(staffId, day, shift)]));

    // 12월에서 1월로: 지운 팀의 마지막 직원이 12월에 떠나면 1월 미리 보기 날에는 그 팀이 없고 그 팀 직원은 쉰다.
    [Fact]
    public void Lookahead_FromDecemberToJanuary_NeedsNoStaffingOfATeamThatEndsWithDecember()
    {
        var staff = Staff(3, 5, lastWorkOfThird: 202612);
        var request = Request(2026, 12, staff, Team(1), Team(2), Team(3, deleted: true));

        var (status, built, solver) = SolveWithLookahead(request);

        Assert.True(status is CpSolverStatus.Feasible or CpSolverStatus.Optimal, status.ToString());
        foreach (var member in staff.Where(s => s.TeamId == 3))
        {
            for (int day = 32; day <= 36; day++)
            {
                Assert.Equal("OFF", ShiftOn(built, solver, member.Id, day));
            }
        }

        foreach (int teamId in new[] { 1, 2 })
        {
            for (int day = 32; day <= 36; day++)
            {
                foreach (string shift in new[] { "D", "E", "N" })
                {
                    Assert.Equal(1, staff.Where(s => s.TeamId == teamId).Count(s => ShiftOn(built, solver, s.Id, day) == shift));
                }
            }
        }

        for (int day = 1; day <= 31; day++) // 12월 자체에서는 지운 팀도 낮·저녁·밤 1명씩이다.
        {
            foreach (string shift in new[] { "D", "E", "N" })
            {
                Assert.Equal(1, staff.Where(s => s.TeamId == 3).Count(s => ShiftOn(built, solver, s.Id, day) == shift));
            }
        }
    }

    [Fact]
    public void Lookahead_ADeletedTeamThatStillWorksNextMonth_StaysStaffedOnThePreviewDays()
    {
        var staff = Staff(3, 5, lastWorkOfThird: 202701);
        var request = Request(2026, 12, staff, Team(1), Team(2), Team(3, deleted: true));

        var (status, built, solver) = SolveWithLookahead(request);

        Assert.True(status is CpSolverStatus.Feasible or CpSolverStatus.Optimal, status.ToString());
        for (int day = 32; day <= 36; day++)
        {
            foreach (string shift in new[] { "D", "E", "N" })
            {
                Assert.Equal(1, staff.Where(s => s.TeamId == 3).Count(s => ShiftOn(built, solver, s.Id, day) == shift));
            }
        }
    }

    // 지우지 않은 팀은 다음 달에도 있으므로, 직원이 모두 이번 달에 떠나면 미리 보기를 이어 갈 수 없다(건너뛰지 않는다).
    [Fact]
    public void Lookahead_ATeamThatIsNotDeletedStaysNextMonth_SoItsLeavingStaffBreakThePreview()
    {
        var staff = Staff(3, 5, lastWorkOfThird: 202612);
        var request = Request(2026, 12, staff, Team(1), Team(2), Team(3));

        var (status, _, _) = SolveWithLookahead(request);

        Assert.Equal(CpSolverStatus.Infeasible, status);
    }

    [Fact]
    public void Generate_DecemberWithATeamThatEndsWithTheYear_GuaranteesJanuary()
    {
        var staff = Staff(3, 5, lastWorkOfThird: 202612);
        var request = Request(2026, 12, staff, Team(1), Team(2), Team(3, deleted: true));
        // 작업 하나로는 다음 달을 이어 가는 첫 근무표 찾기가 시드와 플랫폼에 따라 정한 계산량을 넘기기도 한다(시드 24개 중 8개). 그러면 그 조건 없이 다시 찾아
        // 이 시험이 보려는 것(지운 팀이 다음 달 미리 보기를 막지 않는다)과 상관없이 NextMonthNotGuaranteed가 된다. 작업을 여럿 주면 시드와 상관없이 1~2초에 끝난다.
        request.Options = new GenerationOptions { Workers = Math.Min(4, Environment.ProcessorCount), FixedSeed = 11, FairnessBudget = 0.05 };

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.False(result.NextMonthNotGuaranteed);
        Assert.Empty(result.Warnings);
        AssertTeamsStaffedEveryDay(result, staff, [1, 2, 3]);
    }

    // ── 규칙 검사 ──────────────────────────────────────────────────────────

    [Fact]
    public void Validator_PastRosterOfADeletedTeam_PassesAsBeforeAndShowsItsName()
    {
        var staff = Staff(3, 5, lastWorkOfThird: 202602);
        var teams = new[] { Team(1), Team(2), Team(3, deleted: true) };
        var request = Request(2026, 2, staff, teams);
        var result = new CpSatSchedulerEngine().GenerateSchedule(request);
        Assert.True(result.IsFeasible, result.ErrorMessage);

        var warnings = RosterValidator.ValidateRoster(2026, 2, staff, result.Assignments, RosterRuleSet.Current, null, request.LeaderNightDelegates, null, teams);

        Assert.DoesNotContain(warnings, w => w.IsHardViolation);
        Assert.Equal(15, result.Assignments.Count);
    }

    [Fact]
    public void Validator_RowsOfADeletedTeamThatEndedEarlier_AreReportedAsRetiredAndCountedAsSaved()
    {
        var staff = Staff(3, 5, lastWorkOfThird: 202601);
        var teams = new[] { Team(1), Team(2), Team(3, deleted: true) };
        var assignments = staff.ToDictionary(s => s.Id, s => Enumerable.Range(1, 28).ToDictionary(d => d, _ => "OFF"));

        var warnings = RosterValidator.ValidateRoster(2026, 2, staff, assignments, RosterRuleSet.Current, null, null, null, teams);

        Assert.Equal(5, warnings.Count(w => w.RuleName == "퇴사한 직원"));
        // 모두 쉬는 근무표라 남은 줄의 팀까지 세 팀 모두 날마다 인원이 모자란다.
        Assert.Equal(3 * 28, warnings.Count(w => w.RuleName == "팀 일일 근무 인원"));
        Assert.Contains(warnings, w => w.RuleName == "팀 일일 근무 인원" && w.Message.Contains("소아과"));
    }

    // 지운 팀의 이름을 새 팀이 다시 썼다. 한 옛 근무표에 같은 이름의 팀이 둘이어도 팀은 번호로 가르고 이름으로 맞추지 않는다.
    [Fact]
    public void Validator_TwoTeamsOfTheSameNameInOneRoster_AreToldApartByNumber()
    {
        var staff = Staff(4, 5);
        foreach (var member in staff.Where(s => s.TeamId == 3))
        {
            member.LastWorkMonth = 202602;
        }

        var teams = new[] { Team(1), Team(2), Team(3, deleted: true), Team(4) }; // 팀 3과 팀 4의 이름이 모두 "소아과"다.
        var request = Request(2026, 2, staff, teams);
        var result = new CpSatSchedulerEngine().GenerateSchedule(request);
        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Empty(result.Warnings);
        var fourthDay = staff.Where(s => s.TeamId == 4).First(s => result.Assignments[s.Id][5] == "D");
        result.Assignments[fourthDay.Id][5] = "OFF";

        var warnings = RosterValidator.ValidateRoster(2026, 2, staff, result.Assignments, RosterRuleSet.Current, null, null, null, teams);

        var broken = Assert.Single(warnings, w => w.RuleName == "팀 일일 근무 인원");
        Assert.Equal(5, broken.Day);
        Assert.Contains("낮 0명, 저녁 1명, 밤 1명", broken.Message);
    }

    [Fact]
    public void Validator_WithoutATeamList_StillUsesTheTeamsOfWhoWorks()
    {
        var staff = Staff(2, 5);
        var request = Request(2026, 2, staff, Team(1), Team(2));
        var result = new CpSatSchedulerEngine().GenerateSchedule(request);
        Assert.True(result.IsFeasible, result.ErrorMessage);

        var warnings = RosterValidator.ValidateRoster(2026, 2, staff, result.Assignments, RosterRuleSet.Current, null, request.LeaderNightDelegates);

        Assert.DoesNotContain(warnings, w => w.IsHardViolation);
    }
}

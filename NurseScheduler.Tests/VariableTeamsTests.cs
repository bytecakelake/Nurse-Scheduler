using System;
using System.Collections.Generic;
using System.Linq;
using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>팀이 1~4개일 때의 엔진, 사전 점검, 규칙 검사기. 풀이 경로나 속도에 기대지 않고 결과가 규칙을 지키는지만 본다.</summary>
public class VariableTeamsTests
{
    private const int Year = 2026;
    private const int Month = 2; // 28일: 풀이가 짧다. 2월 2일과 6일이 월요일과 금요일이다.

    private static readonly string[] TeamNames = ["내과", "외과", "소아과", "응급실"];

    private static List<TeamEntity> Teams(int count) =>
        [.. Enumerable.Range(1, count).Select(i => new TeamEntity { Id = i, Name = TeamNames[i - 1] })];

    // 팀마다 리더 1명(k=0), 신규 1명(k=1), 나머지 일반. 번호는 팀 순서대로 이어진다.
    private static List<StaffMemberEntity> Staff(int teamCount, int perTeam)
    {
        var staff = new List<StaffMemberEntity>();
        uint id = 1;
        for (int team = 1; team <= teamCount; team++)
        {
            for (int k = 0; k < perTeam; k++)
            {
                var role = k == 0 ? NurseRole.Leader : k == 1 ? NurseRole.Newbie : NurseRole.General;
                staff.Add(new StaffMemberEntity
                {
                    Id = id++, Name = $"{TeamNames[team - 1]}직원{k}", Role = role, TeamId = team, TeamDisplayName = TeamNames[team - 1], MaxConsecutiveDays = 4, TenureMonths = 24,
                });
            }
        }

        return staff;
    }

    // 작업 하나, 고정 시드, 아주 작은 계산량. 결과가 규칙을 지키는지만 보므로 어떤 근무표가 나와도 된다.
    private static ScheduleRequest Request(int teamCount, int perTeam, int month = Month, int seed = 11)
    {
        var staff = Staff(teamCount, perTeam);
        return new()
        {
            Year = Year,
            Month = month,
            StaffMembers = staff,
            Teams = Teams(teamCount),
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            Options = new GenerationOptions { Workers = Math.Min(1, Environment.ProcessorCount), FixedSeed = seed, FairnessBudget = 0.05 },
        };
    }

    // 엔진과 RosterValidator의 코드를 쓰지 않는 검사: 하루 인원, M, 리더, 신규 짝, 휴무 균등.
    private static void AssertIndependentlyValid(ScheduleRequest request, ScheduleResult result)
    {
        int days = DateTime.DaysInMonth(request.Year, request.Month);
        var staff = request.StaffMembers;
        var teamIds = request.Teams.Select(t => t.Id).ToList();
        string Shift(StaffMemberEntity s, int day) => result.Assignments[s.Id][day];

        int midDays = 0;
        for (int day = 1; day <= days; day++)
        {
            var dow = new DateTime(request.Year, request.Month, day).DayOfWeek;
            bool midDay = dow is DayOfWeek.Monday or DayOfWeek.Friday;
            midDays += midDay ? 1 : 0;

            foreach (int team in teamIds)
            {
                var members = staff.Where(s => s.TeamId == team).ToList();
                foreach (string shift in new[] { "D", "E", "N" })
                {
                    Assert.Equal(1, members.Count(s => Shift(s, day) == shift));
                }
            }

            Assert.Equal(midDay ? 1 : 0, staff.Count(s => Shift(s, day) == "M"));
            Assert.Equal(3 * teamIds.Count + (midDay ? 1 : 0), staff.Count(s => Shift(s, day) is "D" or "E" or "N" or "M")); // 하루 근무 인원은 팀 수 × 3명(월·금은 1명 더)

            // 서로 다른 팀의 신규가 같은 날 같은 근무를 하지 않는다(모든 팀 짝).
            var newbies = staff.Where(s => s.Role == NurseRole.Newbie).ToList();
            foreach (var first in newbies)
            {
                foreach (var second in newbies.Where(n => n.Id > first.Id && n.TeamId != first.TeamId))
                {
                    string shift = Shift(first, day);
                    Assert.False(shift is "D" or "E" or "N" or "M" && shift == Shift(second, day), $"{day}일 {shift}");
                }
            }

            Assert.DoesNotContain(staff.Where(s => s.Role == NurseRole.Leader), s => Shift(s, day) == "E");
        }

        int totalOff = staff.Count * days - (3 * teamIds.Count * days + midDays);
        foreach (var s in staff)
        {
            int off = Enumerable.Range(1, days).Count(day => Shift(s, day) is "OFF" or "W");
            Assert.InRange(off, totalOff / staff.Count, (totalOff + staff.Count - 1) / staff.Count);
        }
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 5)]
    [InlineData(3, 5)]
    [InlineData(4, 5)]
    [InlineData(3, 6)]
    public void Generate_ForOneToFourTeams_KeepsTheDailyHeadcountAndEveryRule(int teamCount, int perTeam)
    {
        var request = Request(teamCount, perTeam);

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Null(result.Error);
        Assert.Empty(result.Warnings); // RosterValidator가 하드 제약 위반을 하나도 찾지 못했다.
        Assert.Equal(teamCount * perTeam, result.Assignments.Count);
        AssertIndependentlyValid(request, result);
    }

    [Fact]
    public void Validator_SeesATeamWithoutStaffAsBreakingTheDailyRuleEveryDay()
    {
        var request = Request(3, 5);
        var assignments = request.StaffMembers.ToDictionary(s => s.Id, s => Enumerable.Range(1, 28).ToDictionary(d => d, _ => "OFF"));

        var warnings = RosterValidator.ValidateRoster(Year, Month, request.StaffMembers, assignments, RosterRuleSet.Current, null, request.LeaderNightDelegates, null, Teams(4));

        var fourth = warnings.Where(w => w.RuleName == "팀 일일 근무 인원" && w.Message.Contains("응급실")).ToList();
        Assert.Equal(28, fourth.Count);
        Assert.All(fourth, w => Assert.Contains("낮 0명, 저녁 0명, 밤 0명", w.Message));
        Assert.DoesNotContain(warnings, w => w.RuleName.Contains("응급실") || w.RuleName.Contains("내과")); // 규칙 이름은 로그에 남으므로 팀 이름이 들어가지 않는다.
    }

    // 모든 팀에서 신규 둘이 같은 날 같은 근무를 한 근무표를 만들어 규칙 검사기가 모든 팀 짝에서 찾는지 본다.
    [Theory]
    [InlineData(1, 2)]
    [InlineData(1, 3)]
    [InlineData(2, 3)]
    public void Validator_FindsTheNewbieRuleBetweenEveryPairOfThreeTeams(int teamA, int teamB)
    {
        var request = Request(3, 5);
        var staff = request.StaffMembers;
        uint newbieA = staff.Single(s => s.TeamId == teamA && s.Role == NurseRole.Newbie).Id;
        uint newbieB = staff.Single(s => s.TeamId == teamB && s.Role == NurseRole.Newbie).Id;
        var assignments = staff.ToDictionary(s => s.Id, s => Enumerable.Range(1, 28).ToDictionary(d => d, _ => "OFF"));
        assignments[newbieA][10] = "D";
        assignments[newbieB][10] = "D";
        assignments[newbieA][11] = "D";
        assignments[newbieB][11] = "E"; // 다른 근무라 문제없다.

        var warnings = RosterValidator.ValidateRoster(Year, Month, staff, assignments, RosterRuleSet.Current, null, request.LeaderNightDelegates, null, request.Teams);

        var found = warnings.Where(w => w.RuleName == "서로 다른 팀 신규 간호사 같은 근무 금지").ToList();
        var violation = Assert.Single(found);
        Assert.Equal(10, violation.Day);
        Assert.True(violation.IsHardViolation);
        Assert.Contains($"{TeamNames[teamA - 1]} '{TeamNames[teamA - 1]}직원1'", violation.Message);
        Assert.Contains($"{TeamNames[teamB - 1]} '{TeamNames[teamB - 1]}직원1'", violation.Message);
    }

    [Fact]
    public void Validator_TwoNewbiesOfTheSameTeamOnTheSameShiftAreNotThisRulesBusiness()
    {
        var request = Request(3, 5);
        var staff = request.StaffMembers;
        staff.First(s => s.TeamId == 1 && s.Role == NurseRole.General).Role = NurseRole.Newbie; // 1팀에 신규가 둘이다.
        var assignments = staff.ToDictionary(s => s.Id, s => Enumerable.Range(1, 28).ToDictionary(d => d, _ => "OFF"));
        foreach (var newbie in staff.Where(s => s.TeamId == 1 && s.Role == NurseRole.Newbie))
        {
            assignments[newbie.Id][10] = "D";
        }

        var warnings = RosterValidator.ValidateRoster(Year, Month, staff, assignments, RosterRuleSet.Current, null, request.LeaderNightDelegates, null, request.Teams);

        Assert.DoesNotContain(warnings, w => w.RuleName == "서로 다른 팀 신규 간호사 같은 근무 금지"); // 같은 팀의 둘은 팀 인원 규칙이 따로 알린다.
        Assert.Contains(warnings, w => w.Day == 10 && w.Message.Contains("내과") && w.Message.Contains("낮 2명"));
    }

    [Fact]
    public void Validator_ReportsEachTeamWhoseHeadcountIsWrongByItsName()
    {
        var request = Request(3, 5);
        var staff = request.StaffMembers;
        var assignments = staff.ToDictionary(s => s.Id, s => Enumerable.Range(1, 28).ToDictionary(d => d, _ => "OFF"));
        // 3번째 팀만 첫날 낮 근무가 둘이다. 1·2번째 팀은 첫날 아무도 일하지 않아 이 날 세 팀이 모두 어긋난다.
        foreach (var s in staff.Where(s => s.TeamId == 3).Take(2))
        {
            assignments[s.Id][1] = "D";
        }

        var warnings = RosterValidator.ValidateRoster(Year, Month, staff, assignments, RosterRuleSet.Current, null, request.LeaderNightDelegates, null, request.Teams);

        var day1 = warnings.Where(w => w.RuleName == "팀 일일 근무 인원" && w.Day == 1).Select(w => w.Message).ToList();
        Assert.Equal(3, day1.Count);
        Assert.Contains(day1, m => m.Contains("내과") && m.Contains("낮 0명"));
        Assert.Contains(day1, m => m.Contains("소아과") && m.Contains("낮 2명"));
    }

    [Fact]
    public void Validator_FlagsATeamWhoseOnlyWrongCountIsTwoOnDay()
    {
        var request = Request(3, 5);
        var staff = request.StaffMembers;
        var assignments = staff.ToDictionary(s => s.Id, s => Enumerable.Range(1, 28).ToDictionary(d => d, _ => "OFF"));
        string[] day1 = ["D", "D", "E", "N"];
        for (int i = 0; i < day1.Length; i++)
        {
            assignments[staff.Where(s => s.TeamId == 1).ElementAt(i).Id][1] = day1[i];
        }

        var warnings = RosterValidator.ValidateRoster(Year, Month, staff, assignments, RosterRuleSet.Current, null, request.LeaderNightDelegates, null, request.Teams);

        Assert.Contains(warnings, w => w.Day == 1 && w.Message.Contains("내과") && w.Message.Contains("낮 2명, 저녁 1명, 밤 1명"));
    }

    [Fact]
    public void Verify_RejectsARosterThatIsOnlyWrongForATeamWithoutStaff()
    {
        var request = Request(3, 5);
        var result = new CpSatSchedulerEngine().GenerateSchedule(request);
        Assert.True(result.IsFeasible, result.ErrorMessage);

        request.Teams = Teams(4); // 4번째 팀에는 직원이 없다.
        var verified = CpSatSchedulerEngine.Verify(result, request);

        Assert.False(verified.IsFeasible);
        Assert.Equal("generation.rule-check-failed", verified.Error!.Code);
    }

    [Fact]
    public void FairnessObjective_CentersTheWorkCountOnTheAverageOfAllTeams()
    {
        var request = Request(3, 5);
        var model = CpSatSchedulerEngine.BuildPhaseModels(request, lookaheadDays: 0).Fairness.Model.Model;

        // 한 달 근무 9 × 28 + 8 = 260회를 직원 15명이 나누면 평균 17회다. 총 근무일 편차 식 두 개씩이 이 값을 쓴다.
        var linear = model.Constraints.Where(c => c.Linear is { } l && l.Vars.Count == 2).Select(c => c.Linear.Domain[0]).ToList();

        Assert.Equal(15, linear.Count(bound => bound == -17));
        Assert.Equal(15, linear.Count(bound => bound == 17));
    }

    [Fact]
    public void Validator_WithoutATeamListUsesTheTeamsOfTheStaff()
    {
        var staff = Staff(3, 5);
        var assignments = staff.ToDictionary(s => s.Id, s => Enumerable.Range(1, 28).ToDictionary(d => d, _ => "OFF"));

        var warnings = RosterValidator.ValidateRoster(Year, Month, staff, assignments, RosterRuleSet.Current);

        // 목록이 없으면 직원이 가리키는 번호로 팀을 만들고 이름은 "{번호}팀"이다. 모든 날 모든 팀이 비어 있다.
        Assert.Equal(28, warnings.Count(w => w.RuleName == "팀 일일 근무 인원" && w.Message.Contains("1팀")));
        Assert.Equal(28, warnings.Count(w => w.RuleName == "팀 일일 근무 인원" && w.Message.Contains("3팀")));
    }

    // 신규 규칙: 모델에 직접 근무를 못 박아 서로 다른 팀의 모든 짝에서 같은 근무는 불가능하고 다른 근무는 가능한지 본다.
    private static bool Solvable(ScheduleRequest request, params (uint Staff, int Day, string Shift)[] pins)
    {
        var built = RosterModel.Build(request, diagnosticMode: false);
        foreach (var (staff, day, shift) in pins)
        {
            built.Model.Add(built.X[(staff, day, shift)] == 1);
        }

        var status = new CpSolver { StringParameters = "num_workers:1 stop_after_first_solution:true random_seed:1" }.Solve(built.Model);
        Assert.True(status is CpSolverStatus.Feasible or CpSolverStatus.Optimal or CpSolverStatus.Infeasible, status.ToString());
        return status != CpSolverStatus.Infeasible;
    }

    [Theory]
    [InlineData(1, 2, "D")]
    [InlineData(1, 2, "E")]
    [InlineData(1, 2, "N")]
    [InlineData(1, 3, "D")]
    [InlineData(1, 3, "E")]
    [InlineData(1, 3, "N")]
    [InlineData(2, 3, "D")]
    [InlineData(2, 3, "E")]
    [InlineData(2, 3, "N")]
    public void NewbieRule_AppliesBetweenEveryPairOfThreeTeams(int teamA, int teamB, string shift)
    {
        var request = Request(3, 5);
        uint newbieA = request.StaffMembers.Single(s => s.TeamId == teamA && s.Role == NurseRole.Newbie).Id;
        uint newbieB = request.StaffMembers.Single(s => s.TeamId == teamB && s.Role == NurseRole.Newbie).Id;
        string other = shift == "D" ? "E" : "D";

        Assert.False(Solvable(request, (newbieA, 12, shift), (newbieB, 12, shift)));
        Assert.True(Solvable(request, (newbieA, 12, shift), (newbieB, 12, other)));
    }

    [Fact]
    public void NewbieRule_AlsoCoversTheMidShiftOnMondaysAndFridays()
    {
        var request = Request(3, 5);
        uint newbieA = request.StaffMembers.Single(s => s.TeamId == 1 && s.Role == NurseRole.Newbie).Id;
        uint newbieB = request.StaffMembers.Single(s => s.TeamId == 3 && s.Role == NurseRole.Newbie).Id;

        // 2026년 2월 6일은 금요일이라 M 근무가 있다. M은 병동에서 1명이라 두 신규가 함께 할 수 없고, 한 명만 M을 하는 것은 가능하다.
        Assert.False(Solvable(request, (newbieA, 6, "M"), (newbieB, 6, "M")));
        Assert.True(Solvable(request, (newbieA, 6, "M"), (newbieB, 6, "D")));
    }

    [Fact]
    public void NewbieRule_IsOnlyAddedWhenAtLeastTwoTeamsHaveNewbies()
    {
        const string Label = "서로 다른 팀의 신규가 같은 날 같은 근무를 하지 않기";
        static IEnumerable<string> Labels(ScheduleRequest r) => RosterModel.Build(r, diagnosticMode: true).Groups.Values;

        Assert.DoesNotContain(Label, Labels(Request(1, 5))); // 팀이 하나면 짝이 없다.

        var oneTeamTwoNewbies = Request(1, 5);
        oneTeamTwoNewbies.StaffMembers[2].Role = NurseRole.Newbie;
        Assert.DoesNotContain(Label, Labels(oneTeamTwoNewbies)); // 같은 팀의 신규끼리는 이 규칙이 아니다.

        var newbiesInOneOfThreeTeams = Request(3, 5);
        foreach (var s in newbiesInOneOfThreeTeams.StaffMembers.Where(s => s.TeamId != 2 && s.Role == NurseRole.Newbie))
        {
            s.Role = NurseRole.General;
        }

        Assert.DoesNotContain(Label, Labels(newbiesInOneOfThreeTeams));
        Assert.Contains(Label, Labels(Request(2, 5)));
        Assert.Contains(Label, Labels(Request(3, 5)));
    }

    // 두 팀의 모델은 팀을 둘로 고정했던 때와 같은 크기다(변수와 제약 수는 그 코드로 같은 입력에서 센 값).
    // 단, 밤 근무 묶음 사이 근무일 규칙(AddNightGapRule)이 밤 근무를 맡을 수 있는 직원(여기서는 전원)마다 마지막 날을 뺀 날 수(일반 31일, 미리 보기 36일)만큼
    // 보조 변수 하나와 제약 넷(정의 셋, 금지 하나)을 더한다: 직원 수 × 30 변수, × 120 제약, 미리 보기는 × 35 변수, × 140 제약.
    // 밤 근무 규칙을 더하면서 직원마다 밤 근무 7회 제한 제약 하나씩이 늘고(직원 10명 +10, 14명 +14), 공정성 모델은 밤 근무 비교 그룹의 편차 변수(추가 밤 근무자 8명 +8, 12명 +12)와 그 제약 둘씩이 줄었다. 두 규칙 전의 값은 (1920, 2728, 2276, 3287)과 (2664, 3560, 3160, 4299).
    // 같은 팀 추가 밤 근무자의 N 횟수를 근속이 같은 사람끼리 고르게 맞추는 비교 그룹(팀마다 근속 24개월 한 묶음)이 더해져 공정성 모델은 편차 변수가
    // 추가 밤 근무자 수만큼(8명 +8, 12명 +12), 그 제약이 둘씩(+16, +24) 늘었다: (2618, 4681) → (2626, 4697), (3638, 6249) → (3650, 6273). 첫 근무표 모델은 같다.
    // 하루짜리 밤 선호 변수와 제약은 추가 밤 근무자마다 2~30일의 29개씩이다. 첫날은 전월 마지막 날의 근무를 알 때만 센다.
    [Theory]
    [InlineData(5, 2220, 3938, 2858, 4929)]
    [InlineData(7, 3084, 5254, 3998, 6621)]
    public void TwoTeamModel_HasTheSameSizeAsBeforeTeamsBecameData(int perTeam, int variables, int constraints, int fairnessVariables, int fairnessConstraints)
    {
        var request = Request(2, perTeam, month: 5);
        request.WantedRequests =
        [
            new WantedOffEntity { StaffMemberId = 2, Year = 2026, Month = 5, Day = 7 },
            new WantedOffEntity { StaffMemberId = 3, Year = 2026, Month = 6, Day = 2 },
        ];
        request.Carryover = new()
        {
            [2] = new PreviousMonthCarryover { StaffMemberId = 2, ConsecutiveWorkDaysAtMonthEnd = 3, Last4DaysShifts = ["OFF", "D", "D", "D"] },
        };

        var plain = RosterModel.Build(request, diagnosticMode: false).Model.Model;
        var fairness = CpSatSchedulerEngine.BuildPhaseModels(request, lookaheadDays: 5).Fairness.Model.Model;

        Assert.Equal((variables, constraints), (plain.Variables.Count, plain.Constraints.Count));
        Assert.Equal((fairnessVariables, fairnessConstraints), (fairness.Variables.Count, fairness.Constraints.Count));
    }

    [Fact]
    public void Lookahead_AppliesTheDailyRuleToEveryTeamIncludingTheThird()
    {
        var request = Request(3, 5, month: 5);
        var thirdTeam = request.StaffMembers.Where(s => s.TeamId == 3).ToList();
        var (feasibility, fairness) = CpSatSchedulerEngine.BuildPhaseModels(request, CpSatSolverSettings.LookaheadDays);

        // 미리 보는 날(6월 2일 = 5월 31일 + 2)에 3팀 모두 쉬면 그날 3팀 낮·저녁·밤을 채울 수 없다.
        foreach (var built in new[] { feasibility, fairness })
        {
            foreach (var s in thirdTeam)
            {
                built.Model.Add(built.X[(s.Id, 31 + 2, "OFF")] == 1);
            }

            var status = new CpSolver { StringParameters = "num_workers:1 stop_after_first_solution:true random_seed:1" }.Solve(built.Model);
            Assert.Equal(CpSolverStatus.Infeasible, status);
        }
    }

    [Fact]
    public void Generate_WhenTheThirdTeamCannotWorkOnTheNextMonthsFirstDay_SaysNextMonthIsNotGuaranteed()
    {
        var request = Request(3, 5, month: 5);
        request.WantedRequests = [.. request.StaffMembers.Where(s => s.TeamId == 3).Select(s => new WantedOffEntity { StaffMemberId = s.Id, Year = 2026, Month = 6, Day = 1 })];

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.True(result.NextMonthNotGuaranteed);
        Assert.Empty(result.Warnings);
        AssertIndependentlyValid(request, result);
    }

    [Fact]
    public void FairnessGroups_ArePerTeamForDayAndEvening_AndWardWideForLeadersAndM_WithOneNightGroupPerTeamOfEqualTenureExtraNightWorkers()
    {
        var request = Request(3, 5);

        var groups = CpSatSchedulerEngine.FairnessGroups(request);

        foreach (int team in new[] { 1, 2, 3 })
        {
            foreach (string shift in new[] { "D", "E" })
            {
                var group = Assert.Single(groups, g => g.Shift == shift && g.Members.All(m => m.TeamId == team) && g.Members.All(m => m.Role != NurseRole.Leader));
                Assert.Equal(4, group.Members.Count);
            }
        }

        Assert.Equal(3, Assert.Single(groups, g => g.Shift == "D" && g.Members.All(m => m.Role == NurseRole.Leader)).Members.Count);
        Assert.Equal(3, Assert.Single(groups, g => g.Shift == "M" && g.Members.All(m => m.Role == NurseRole.Leader)).Members.Count);
        Assert.Equal(12, Assert.Single(groups, g => g.Shift == "M" && g.Members.All(m => m.Role != NurseRole.Leader)).Members.Count);
        // 밤 근무: 팀마다 추가 밤 근무자 4명이 같은 근속(24개월)이라 비교 그룹 하나씩이다. 리더는 넣지 않는다.
        foreach (int team in new[] { 1, 2, 3 })
        {
            Assert.Equal(4, Assert.Single(groups, g => g.Shift == "N" && g.Members.All(m => m.TeamId == team)).Members.Count);
        }

        Assert.Equal(12, groups.Count);
    }

    [Theory]
    [InlineData(1, 31, 3 * 31 + 9)]
    [InlineData(2, 31, 6 * 31 + 9)]
    [InlineData(3, 31, 9 * 31 + 9)]
    [InlineData(4, 28, 12 * 28 + 8)]
    public void TotalWorkingShifts_IsThreePerTeamPerDayPlusTheMidShift(int teams, int days, int expected)
    {
        int month = days == 31 ? 5 : 2; // 2026년 5월은 월요일 4일·금요일 5일(M 9일), 2월은 4일씩(M 8일)이다.

        Assert.Equal(expected, RosterMath.TotalWorkingShifts(2026, month, teams));
    }

    [Fact]
    public void OffDaysRange_FollowsTheNumberOfTeams()
    {
        // 직원 15명이 3팀: 9 × 28 + 8 = 260회 근무, 휴무는 15 × 28 − 260 = 160일 → 1인당 10.67일.
        Assert.Equal((10, 11), RosterMath.OffDaysRange(2026, 2, 15, 3));
        // 같은 직원 수에 팀이 둘이면 근무가 적어 휴무가 더 많다: 15 × 28 − (6 × 28 + 8) = 244일.
        Assert.Equal((16, 17), RosterMath.OffDaysRange(2026, 2, 15, 2));
    }

    // 사전 점검
    private static List<string> Issues(ScheduleRequest request) => InfeasibilityDiagnostics.PreValidate(request).Issues;

    [Fact]
    public void PreCheck_NamesATeamThatHasNoStaff()
    {
        var request = Request(3, 5);
        request.StaffMembers.RemoveAll(s => s.TeamId == 3);

        var issues = Issues(request);

        var issue = Assert.Single(issues);
        Assert.StartsWith("[소아과 인력 부족] 소아과에는 간호사가 3명 이상 있어야 합니다(현재 0명)", issue);
        Assert.Contains("삭제", issue);
    }

    [Fact]
    public void PreCheck_NamesATeamThatIsTooSmallAndOnlyThatTeam()
    {
        var request = Request(4, 5);
        request.StaffMembers.RemoveAll(s => s.TeamId == 2 && s.Role == NurseRole.General); // 외과는 리더와 신규 둘뿐

        var issues = Issues(request);

        Assert.Contains(issues, i => i.StartsWith("[외과 인력 부족]") && i.Contains("현재 2명"));
        Assert.DoesNotContain(issues, i => i.Contains("내과") || i.Contains("소아과") || i.Contains("응급실"));
    }

    [Fact]
    public void PreCheck_ReportsEachTeamWithoutNightDelegatesByName()
    {
        var request = Request(3, 5);
        var noDelegatesInThird = request.StaffMembers.Where(s => s.TeamId == 3).Select(s => s.Id).ToHashSet();
        request.LeaderNightDelegates.ExceptWith(noDelegatesInThird);

        var issues = Issues(request);

        Assert.Contains(issues, i => i.StartsWith("[소아과 추가 밤 근무자 없음]"));
        Assert.DoesNotContain(issues, i => i.Contains("내과") || i.Contains("외과"));
    }

    [Fact]
    public void PreCheck_ReportsAWantedOffOverlapInTheTeamWhereItHappens()
    {
        var request = Request(3, 5);
        request.WantedRequests = [.. request.StaffMembers.Where(s => s.TeamId == 3).Take(3).Select(s => new WantedOffEntity { StaffMemberId = s.Id, Year = Year, Month = Month, Day = 9 })];

        var issues = Issues(request);

        Assert.Contains(issues, i => i.StartsWith("[희망 휴무 겹침] 9일 소아과 희망 휴무가 3명이라"));
    }

    [Fact]
    public void PreCheck_OfTwoTeamsKeepsTheMessagesItHadForTeam1And2()
    {
        var request = Request(2, 5);
        request.Teams = [new TeamEntity { Id = 1, Name = "1팀" }, new TeamEntity { Id = 2, Name = "2팀" }];
        request.StaffMembers.RemoveAll(s => s.TeamId == 2);

        var issues = Issues(request);

        Assert.Contains(issues, i => i.StartsWith("[2팀 인력 부족] 2팀에는 간호사가 3명 이상 있어야 합니다(현재 0명). 매일 낮(D), 저녁(E), 밤(N)에 1명씩 배정해야 하기 때문입니다."));
    }

    // 팀 이름은 사용자가 정하므로 받침 유무에 따라 달라지는 조사(은/는, 이/가, 을/를, 과/와)를 이름 바로 뒤에 쓰지 않는다.
    [Fact]
    public void PreCheckTexts_NeverPutAParticleThatDependsOnTheFinalConsonantRightAfterATeamName()
    {
        string[] names = ["소아과", "ICU", "응급실", "중환자실"];
        var teams = names.Select((n, i) => new TeamEntity { Id = i + 1, Name = n }).ToList();
        var staff = new List<StaffMemberEntity>();
        uint id = 1;
        // 소아과, ICU: 연속 근무를 하루로 제한해 근무 인원이 모자라고, 추가 밤 근무자는 없다. ICU는 희망 휴무가 겹친다.
        foreach (int team in new[] { 1, 2 })
        {
            for (int k = 0; k < 3; k++) staff.Add(new() { TenureMonths = 24, Id = id++, Name = $"직원{id}", Role = NurseRole.General, TeamId = team, MaxConsecutiveDays = 1 });
        }

        for (int k = 0; k < 8; k++) staff.Add(new() { TenureMonths = 24, Id = id++, Name = $"직원{id}", Role = NurseRole.Leader, TeamId = 3, MaxConsecutiveDays = 4 }); // 응급실: 리더가 너무 많다.
        for (int k = 0; k < 3; k++) staff.Add(new() { TenureMonths = 24, Id = id++, Name = $"직원{id}", Role = NurseRole.Leader, TeamId = 4, MaxConsecutiveDays = 4 }); // 중환자실: 리더만 있다.
        var request = new ScheduleRequest
        {
            Year = Year, Month = Month, StaffMembers = staff, Teams = teams,
            WantedRequests = [new WantedOffEntity { StaffMemberId = staff.First(s => s.TeamId == 2).Id, Year = Year, Month = Month, Day = 5 }],
        };

        var issues = Issues(request);

        foreach (string tag in new[] { "소아과 근무 인원 부족", "ICU 근무 인원 부족", "소아과 추가 밤 근무자 없음", "희망 휴무 겹침", "응급실 리더 수", "중환자실 역할 구성" })
        {
            Assert.Contains(issues, i => i.Contains(tag));
        }

        Assert.Contains(issues, i => i.Contains("소아과에서는 매일 3명씩") && !i.Contains("소아과은"));
        Assert.Contains(issues, i => i.Contains("ICU에서는 매일 3명씩"));
        Assert.All(issues, i => Assert.DoesNotMatch(@"(소아과|ICU|응급실|중환자실)(은|는|이|가|을|를|과|와|으로|로)(?![가-힣])", i));
    }

    [Fact]
    public void Generate_WithAnEmptyTeam_StopsAtThePreCheckAndNamesTheTeam()
    {
        var request = Request(3, 5);
        request.StaffMembers.RemoveAll(s => s.TeamId == 3);

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.False(result.IsFeasible);
        Assert.True(result.PreCheckFailed);
        Assert.Contains(result.DiagnosticBottlenecks, b => b.Contains("소아과"));
    }

    [Fact]
    public void Generate_WithOneTeamOfThreeAndEveryoneNeeded_IsRefusedByThePreCheckNotSolved()
    {
        // 한 팀 3명이면 3명이 매일 일해야 하는데 휴무를 고르게 나눌 수 없다.
        var request = Request(1, 3);

        var result = new CpSatSchedulerEngine().GenerateSchedule(request);

        Assert.False(result.IsFeasible);
        Assert.True(result.PreCheckFailed);
    }

    [Fact]
    public void ModelRules_AreTheSameWhetherTheTeamsListIsGivenOrDerivedFromTheStaff()
    {
        var withList = Request(3, 5);
        var derived = Request(3, 5);
        derived.Teams = [];

        var a = RosterModel.Build(withList, diagnosticMode: false).Model.Model;
        var b = RosterModel.Build(derived, diagnosticMode: false).Model.Model;

        Assert.Equal((a.Variables.Count, a.Constraints.Count), (b.Variables.Count, b.Constraints.Count));
    }
}

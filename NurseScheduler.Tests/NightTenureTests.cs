using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>밤 근무 규칙: 1인 월 7회 제한, 같은 팀 추가 밤 근무자의 근속 순서, 공정성에서 밤 근무 제외(사전 점검, 모델, 규칙 검사기, 진단).</summary>
public class NightTenureTests
{
    // 팀마다 리더 1명과 일반 5명(1팀 2~6번, 2팀 8~12번). 근속은 번호가 클수록 짧다(2번 90개월, 3번 80, 4번 70, 5번 60, 6번 50).
    private static List<StaffMemberEntity> Staff()
    {
        var staff = new List<StaffMemberEntity>();
        uint id = 1;
        foreach (int team in new[] { 1, 2 })
        {
            for (int k = 0; k < 6; k++)
            {
                staff.Add(new StaffMemberEntity
                {
                    Id = id, Name = $"{team}팀-{k}", Role = k == 0 ? NurseRole.Leader : NurseRole.General, TeamId = team,
                    TenureMonths = k == 0 ? null : 100 - k * 10,
                });
                id++;
            }
        }

        return staff;
    }

    private static ScheduleRequest Request(List<StaffMemberEntity>? staff = null, int month = 6, HashSet<uint>? delegates = null)
    {
        staff ??= Staff();
        return new ScheduleRequest
        {
            Year = 2026, Month = month, StaffMembers = staff,
            LeaderNightDelegates = delegates ?? staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
        };
    }

    private static LinearExpr Nights(RosterModel built, uint id, int days) =>
        LinearExpr.Sum(Enumerable.Range(1, days).Select(d => built.X[(id, d, ShiftCodes.Night)]));

    private static CpSolverStatus Solve(CpModel model)
    {
        var solver = new CpSolver { StringParameters = "num_workers:1 max_time_in_seconds:60 random_seed:1" };
        return solver.Solve(model);
    }

    private static bool IsSolvable(RosterModel built, params BoundedLinearExpression[] extra)
    {
        var model = built.Model;
        var copy = new CpModel();
        copy.Model.MergeFrom(model.Model);
        foreach (var e in extra)
        {
            copy.Add(e);
        }

        var status = Solve(copy);
        Assert.True(status is CpSolverStatus.Feasible or CpSolverStatus.Optimal or CpSolverStatus.Infeasible, $"solver status {status}");
        return status is CpSolverStatus.Feasible or CpSolverStatus.Optimal;
    }

    // ---- 모델: 1인 월 7회 ----

    [Fact]
    public void Model_AllowsSevenNightsAndForbidsEight()
    {
        var request = Request();
        var built = RosterModel.Build(request, diagnosticMode: false);
        int days = built.DaysInMonth;

        // 6번은 1팀에서 근속이 가장 짧아 밤 근무를 가장 많이 맡을 수 있다. 근속이 긴 사람이 7회를 하면 순서 때문에 팀의 밤 근무를 채울 수 없다.
        Assert.True(IsSolvable(built, Nights(built, 6, days) == 7));
        Assert.False(IsSolvable(built, Nights(built, 6, days) >= 8));
    }

    [Fact]
    public void Model_CountsOnlyTheMonthsOwnDaysForTheCap()
    {
        var request = Request();
        var built = RosterModel.Build(request, diagnosticMode: false, lookaheadDays: 5);
        int days = built.DaysInMonth;

        // 이번 달 7회에 미리 보는 날의 밤 근무가 더해져도 된다(미리 보는 날은 한 달 몫의 규칙에 세지 않는다).
        Assert.True(IsSolvable(built, Nights(built, 6, days) == 7, built.X[(6, days + 3, ShiftCodes.Night)] == 1));
        Assert.True(IsSolvable(built, Nights(built, 6, days) == 7, built.X[(6, days + 3, ShiftCodes.Night)] == 1, built.X[(6, days + 4, ShiftCodes.Night)] == 1));
    }

    [Fact]
    public void Model_NightsInThePreviousMonthDoNotCountForTheCap()
    {
        var request = Request();
        request.Carryover[6] = new PreviousMonthCarryover
        {
            StaffMemberId = 6, Last4DaysShifts = ["OFF", "N", "N", "N"], ConsecutiveWorkDaysAtMonthEnd = 3, ConsecutiveNightsAtMonthEnd = 3,
        };
        var built = RosterModel.Build(request, diagnosticMode: false);
        Assert.True(IsSolvable(built, Nights(built, 6, built.DaysInMonth) == 7));
    }

    // ---- 모델: 근속 순서 ----

    [Fact]
    public void Model_LongerTenureNeverHasMoreNightsThanShorterTenureInTheSameTeam()
    {
        var request = Request();
        var built = RosterModel.Build(request, diagnosticMode: false);
        int days = built.DaysInMonth;

        // 3번(근속 80)이 4번(근속 70)보다 길다 → 3번이 더 많이 할 수 없다.
        Assert.False(IsSolvable(built, Nights(built, 3, days) >= Nights(built, 4, days) + 1));
        Assert.True(IsSolvable(built, Nights(built, 4, days) >= Nights(built, 3, days) + 1));
        Assert.True(IsSolvable(built, Nights(built, 3, days) == Nights(built, 4, days)));
    }

    [Fact]
    public void Model_EqualTenureHasNoOrder_AndOtherTeamsAreNotCompared()
    {
        var staff = Staff();
        staff[3].TenureMonths = staff[2].TenureMonths; // 3번과 4번의 근속이 같다.
        var built = RosterModel.Build(Request(staff), diagnosticMode: false);
        int days = built.DaysInMonth;

        Assert.True(IsSolvable(built, Nights(built, 3, days) >= Nights(built, 4, days) + 1));
        Assert.True(IsSolvable(built, Nights(built, 4, days) >= Nights(built, 3, days) + 1));

        // 다른 팀과는 견주지 않는다. 2팀의 근속을 10~50개월로 낮추면 1팀 2번(90개월)이 2팀 12번(50개월)보다 길지만,
        // 팀 안의 순서만 지키면 2번이 12번보다 많이 해도 된다(팀을 가로지르는 규칙이 있다면 막힌다).
        var otherTeams = Staff();
        foreach (var s in otherTeams.Where(s => s.TeamId == 2 && s.Role != NurseRole.Leader))
        {
            s.TenureMonths = (int)(s.Id - 7) * 10;
        }

        var other = RosterModel.Build(Request(otherTeams), diagnosticMode: false);
        Assert.True(IsSolvable(other, Nights(other, 2, days) >= Nights(other, 12, days) + 1));
    }

    [Fact]
    public void Model_OnlyChosenExtraNightWorkersAreOrdered()
    {
        // 4번을 추가 밤 근무자로 고르지 않으면 4번은 밤 근무가 없으므로 3번과 견줄 일이 없다(3번이 더 많아도 된다).
        var delegates = Staff().Where(s => s.Role != NurseRole.Leader && s.Id != 4).Select(s => s.Id).ToHashSet();
        var built = RosterModel.Build(Request(delegates: delegates), diagnosticMode: false);
        Assert.True(IsSolvable(built, Nights(built, 3, built.DaysInMonth) >= 1));
    }

    [Fact]
    public void GeneratedRoster_NeverBreaksTheCapOrTheTenureOrder()
    {
        foreach (int month in new[] { 6, 7 })
        {
            var request = Request(month: month);
            request.RandomSeed = 11 + month;
            request.Options = TestRosters.Quick();
            var result = new CpSatSchedulerEngine().GenerateSchedule(request);
            Assert.True(result.IsFeasible, result.ErrorMessage);

            int days = DateTime.DaysInMonth(2026, month);
            int Count(uint id) => Enumerable.Range(1, days).Count(d => result.Assignments[id][d] == ShiftCodes.Night);
            foreach (var s in request.StaffMembers)
            {
                Assert.True(Count(s.Id) <= 7, $"{s.Name}: {Count(s.Id)}");
            }

            foreach (var a in request.StaffMembers.Where(s => s.Role != NurseRole.Leader))
            {
                foreach (var b in request.StaffMembers.Where(s => s.Role != NurseRole.Leader && s.TeamId == a.TeamId && s.TenureMonths < a.TenureMonths))
                {
                    Assert.True(Count(a.Id) <= Count(b.Id), $"{a.Name} {Count(a.Id)} > {b.Name} {Count(b.Id)}");
                }
            }
        }
    }

    // ---- 공정성에서 밤 근무 제외 ----

    [Fact]
    public void FairnessGroups_HaveNoNightGroupWhenEveryTenureIsDifferent()
    {
        // 근속이 모두 다르면 같은 근속의 묶음이 없다. 순서는 하드 제약이 정하므로 비교할 것이 없다.
        var groups = CpSatSchedulerEngine.FairnessGroups(Request());
        Assert.DoesNotContain(groups, g => g.Shift == ShiftCodes.Night);
        Assert.Contains(groups, g => g.Shift == ShiftCodes.Day);
    }

    [Fact]
    public void FairnessGroups_HaveOneNightGroupPerTeamAndEqualTenureSetOfTwoOrMoreSelectedExtraNightWorkers()
    {
        // 1팀 일반 5명의 근속: 2번 24, 3번 24, 4번 30, 5번 30, 6번 30. 7번 이후 2팀: 8번 24, 9번 24(밤 근무자에서 뺀다), 10번 40, 11번 근속 없음, 12번 40.
        var staff = Staff();
        foreach (var s in staff)
        {
            s.TenureMonths = s.Id switch
            {
                2 or 3 or 8 or 9 => 24,
                4 or 5 or 6 => 30,
                10 or 12 => 40,
                11 => null,
                _ => null, // 리더
            };
        }

        var delegates = staff.Where(s => s.Role != NurseRole.Leader && s.Id != 9).Select(s => s.Id).ToHashSet();
        var nightGroups = CpSatSchedulerEngine.FairnessGroups(Request(staff, delegates: delegates)).Where(g => g.Shift == ShiftCodes.Night).ToList();

        var ids = nightGroups.Select(g => g.Members.Select(m => m.Id).Order().ToArray()).OrderBy(g => g[0]).ToList();
        Assert.Equal(new[] { new uint[] { 2, 3 }, [4, 5, 6], [10, 12] }, ids); // 9번은 밤 근무자가 아니라 8번 혼자라 그룹이 없고, 11번은 근속이 없다.
        Assert.All(nightGroups, g => Assert.Single(g.Members.Select(m => (m.TeamId, m.TenureMonths)).Distinct()));
        Assert.DoesNotContain(nightGroups, g => g.Members.Any(m => m.Role == NurseRole.Leader));
    }

    [Fact]
    public void MaxFairnessSpread_CountsTheNightsOfEqualTenureExtraNightWorkers_ButNotOfDifferentTenures()
    {
        var staff = Staff();
        staff[1].TenureMonths = 24; // 2번과 3번이 같은 근속이다.
        staff[2].TenureMonths = 24;
        var request = Request(staff, delegates: staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet());
        var roster = Roster(staff, 30, (2, [1, 2, 3, 6, 7, 8, 11]), (4, [1, 2, 3]));

        // 같은 근속인 2번(7회)과 3번(0회)은 7회 차이이고, 근속이 다른 4번(3회)과는 견주지 않는다.
        Assert.Equal(7, CpSatSchedulerEngine.MaxFairnessSpread(request, roster));
        staff[2].TenureMonths = 25;
        Assert.Equal(0, CpSatSchedulerEngine.MaxFairnessSpread(Request(staff, delegates: request.LeaderNightDelegates), roster));
    }

    [Fact]
    public void MaxSpread_OfASavedRoster_UsesTheSameNightGroups()
    {
        // 저장된 근무표는 추가 밤 근무자 선택을 모르므로, 밤 근무가 1회 이상인 리더가 아닌 직원을 선택한 것으로 본다.
        var staff = Staff();
        staff[1].TenureMonths = 24;
        staff[2].TenureMonths = 24;
        var roster = Roster(staff, 30, (2, [1, 2, 3, 6, 7, 8, 11]), (3, [20]));

        Assert.Equal(6, RosterIssueFinder.MaxSpread(2026, 6, staff, [new() { Id = 1, Name = "1팀" }, new() { Id = 2, Name = "2팀" }], roster));
    }

    [Fact]
    public void MaxSpread_OfASavedRoster_DoesNotCompareAnEqualTenureNonLeaderWithoutNights()
    {
        // 같은 근속의 2번(밤 7회)과 3번(밤 0회): 저장된 근무표는 밤 근무가 1회 이상인 사람만 추가 밤 근무자로 보므로 2번 혼자라 비교 그룹이 없다.
        // 리더가 아닌 모든 직원을 밤 근무자로 보면 7회 차이가 난다.
        var staff = Staff();
        staff[1].TenureMonths = 24;
        staff[2].TenureMonths = 24;
        var roster = Roster(staff, 30, (2, [1, 2, 3, 6, 7, 8, 11]));

        Assert.Equal(0, RosterIssueFinder.MaxSpread(2026, 6, staff, [new() { Id = 1, Name = "1팀" }, new() { Id = 2, Name = "2팀" }], roster));
    }

    // ---- 규칙 검사기 ----

    private static Dictionary<uint, Dictionary<int, string>> Roster(List<StaffMemberEntity> staff, int days, params (uint Id, int[] NightDays)[] nights)
    {
        var roster = staff.ToDictionary(s => s.Id, _ => Enumerable.Range(1, days).ToDictionary(d => d, _ => ShiftCodes.Off));
        foreach (var (id, nightDays) in nights)
        {
            foreach (int d in nightDays)
            {
                roster[id][d] = ShiftCodes.Night;
            }
        }

        return roster;
    }

    private static List<ValidationWarning> Validate(List<StaffMemberEntity> staff, Dictionary<uint, Dictionary<int, string>> roster, IReadOnlySet<uint>? delegates) =>
        RosterValidator.ValidateRoster(2026, 6, staff, roster, RosterRuleSet.Current, [], delegates, null,
            [new TeamEntity { Id = 1, Name = "1팀" }, new TeamEntity { Id = 2, Name = "2팀" }]);

    /// <summary>저장했거나 가져온 근무표의 검사. 앱과 CLI처럼 리더가 아닌 모든 직원을 밤 근무 허용 범위로 넘긴다.</summary>
    private static List<ValidationWarning> SavedValidate(List<StaffMemberEntity> staff, Dictionary<uint, Dictionary<int, string>> roster) =>
        RosterValidator.ValidateRoster(2026, 6, staff, roster, RosterRuleSet.Current, [], staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(), null,
            [new TeamEntity { Id = 1, Name = "1팀" }, new TeamEntity { Id = 2, Name = "2팀" }], savedRoster: true);

    [Fact]
    public void Validator_RejectsMoreThanSevenNights_AlsoForALeaderAndForSavedRosters()
    {
        var staff = Staff();
        int[] eight = [1, 2, 3, 6, 7, 8, 11, 12]; // 간격과 상관없이 횟수만 본다.
        int[] seven = [1, 2, 3, 6, 7, 8, 11];

        var over = Validate(staff, Roster(staff, 30, (3, eight)), staff.Select(s => s.Id).ToHashSet());
        Assert.Contains(over, w => w.RuleName == RosterValidator.NightCapRule && w.StaffMemberId == 3 && w.IsHardViolation);

        var saved = SavedValidate(staff, Roster(staff, 30, (3, eight))); // 저장했거나 가져온 근무표
        Assert.Contains(saved, w => w.RuleName == RosterValidator.NightCapRule && w.StaffMemberId == 3);

        var leader = SavedValidate(staff, Roster(staff, 30, (1, eight)));
        Assert.Contains(leader, w => w.RuleName == RosterValidator.NightCapRule && w.StaffMemberId == 1);

        var ok = SavedValidate(staff, Roster(staff, 30, (3, seven)));
        Assert.DoesNotContain(ok, w => w.RuleName == RosterValidator.NightCapRule);
    }

    [Fact]
    public void Validator_RejectsALongerTenureWithMoreNightsInTheSameTeam_ForGeneratedRosters()
    {
        var staff = Staff();
        HashSet<uint> chosen = [3, 4]; // 추가 밤 근무자로 이 둘만 골랐다.

        // 3번(근속 80) 2회, 4번(근속 70) 1회 → 위반. 3번 1회, 4번 2회 → 괜찮다.
        var bad = Validate(staff, Roster(staff, 30, (3, [1, 2]), (4, [10])), chosen);
        var warning = Assert.Single(bad, w => w.RuleName == RosterValidator.TenureOrderRule);
        Assert.Equal(3u, warning.StaffMemberId);
        Assert.True(warning.IsHardViolation);
        Assert.Contains("'1팀-2'(근속 80개월)", warning.Message);
        Assert.Contains("'1팀-3'(근속 70개월)", warning.Message);

        var good = Validate(staff, Roster(staff, 30, (3, [1]), (4, [10, 11])), chosen);
        Assert.DoesNotContain(good, w => w.RuleName == RosterValidator.TenureOrderRule);

        // 같은 근속은 순서가 없고, 다른 팀과는 견주지 않는다.
        staff[3].TenureMonths = staff[2].TenureMonths;
        Assert.DoesNotContain(Validate(staff, Roster(staff, 30, (3, [1, 2]), (4, [10])), chosen), w => w.RuleName == RosterValidator.TenureOrderRule);
        staff[8].TenureMonths = 10;
        Assert.DoesNotContain(Validate(staff, Roster(staff, 30, (3, [1, 2]), (9, [10])), new HashSet<uint> { 3, 9 }), w => w.RuleName == RosterValidator.TenureOrderRule);
    }

    [Fact]
    public void Validator_ForSavedRosters_ComparesOnlyPeopleWithAtLeastOneNight_AndSkipsMissingTenure()
    {
        var staff = Staff();

        // 4번은 밤 근무가 없고 추가 밤 근무자인지 알 수 없으므로 견주지 않는다.
        Assert.DoesNotContain(SavedValidate(staff, Roster(staff, 30, (3, [1, 2]))), w => w.RuleName == RosterValidator.TenureOrderRule);

        // 둘 다 밤 근무가 있으면 견준다.
        var bad = SavedValidate(staff, Roster(staff, 30, (3, [1, 2]), (4, [10])));
        Assert.Contains(bad, w => w.RuleName == RosterValidator.TenureOrderRule && w.StaffMemberId == 3);

        // 근속 월수가 없는 사람은 견주지 않는다.
        staff[3].TenureMonths = null;
        Assert.DoesNotContain(SavedValidate(staff, Roster(staff, 30, (3, [1, 2]), (4, [10]))), w => w.RuleName == RosterValidator.TenureOrderRule);
    }

    [Fact]
    public void Validator_ForGeneratedRosters_SelectedPeopleWithoutNightsAreStillCompared()
    {
        var staff = Staff();
        HashSet<uint> chosen = [3, 4];

        // 근속이 짧은 4번이 0회, 긴 3번이 1회: 선택한 추가 밤 근무자끼리이므로 위반이다.
        Assert.Contains(Validate(staff, Roster(staff, 30, (3, [1])), chosen), w => w.RuleName == RosterValidator.TenureOrderRule);
    }

    // ---- 사전 점검 ----

    private static List<string> Pre(ScheduleRequest request) => InfeasibilityDiagnostics.PreValidate(request).Issues;

    [Fact]
    public void PreValidate_BlocksWhenASelectedExtraNightWorkerHasNoTenure_AndNamesThem()
    {
        var staff = Staff();
        staff[4].TenureMonths = null; // 1팀-4(5번)
        var issues = Pre(Request(staff));

        var issue = Assert.Single(issues, i => i.StartsWith("[1팀 근속 월수 입력 필요]"));
        Assert.Contains("'1팀-4'", issue);
        Assert.Contains("직원 화면", issue);
        Assert.DoesNotContain(issues, i => i.StartsWith("[2팀"));

        // 추가 밤 근무자로 고르지 않았으면 막지 않는다. 리더는 근속 월수가 없어도 된다(다른 입력은 충분하다).
        var notChosen = Request(staff, delegates: staff.Where(s => s.Role != NurseRole.Leader && s.Id != 5).Select(s => s.Id).ToHashSet());
        Assert.DoesNotContain(Pre(notChosen), i => i.Contains("근속 월수"));
        Assert.Empty(Pre(Request()));
    }

    [Fact]
    public void PreValidate_TheTenureBlockGetsAFixItTargetOnTheStaffPage()
    {
        var staff = Staff();
        staff[4].TenureMonths = null;
        var check = ViewModels.PreCheckIssue.Describe(Pre(Request(staff)).Single(i => i.Contains("근속 월수")));

        Assert.Equal(ViewModels.GenerateChoice.GoStaff, check.Fix);
    }

    [Theory]
    [InlineData(4, true)]  // 6월: 30 − 4 = 26회 ≤ 4 × 7
    [InlineData(3, false)] // 26 > 21
    public void PreValidate_NightCapNeedsEnoughExtraNightWorkers_TightestFitAcceptedOneLessRejected(int perTeam, bool accepted)
    {
        var staff = Staff();
        var delegates = staff.Where(s => s.Role != NurseRole.Leader && (s.Id - 1) % 6 <= perTeam).Select(s => s.Id).ToHashSet();
        var issues = Pre(Request(staff, delegates: delegates));

        Assert.Equal(accepted, !issues.Any(i => i.StartsWith("[1팀 추가 밤 근무자 부족]")));
        if (!accepted)
        {
            var issue = issues.First(i => i.StartsWith("[1팀 추가 밤 근무자 부족]"));
            Assert.Contains("26회가 남는데", issue);
            Assert.Contains("최대 21회", issue);
            Assert.Contains("4명 이상", issue);
        }
    }

    [Fact]
    public void PreValidate_NightCapConditionCountsLeadersInTheTeam()
    {
        // 리더가 둘이면 팀 밤 근무 30 − 8 = 22회, 추가 밤 근무자 3명(21회)으로는 모자라고 4명이면 된다.
        var staff = Staff();
        staff[1].Role = NurseRole.Leader;
        var three = staff.Where(s => s.Role != NurseRole.Leader && s.TeamId == 1 && s.Id <= 5).Select(s => s.Id)
            .Concat(staff.Where(s => s.TeamId == 2 && s.Role != NurseRole.Leader).Select(s => s.Id)).ToHashSet();
        Assert.Contains(Pre(Request(staff, delegates: three)), i => i.StartsWith("[1팀 추가 밤 근무자 부족]") && i.Contains("22회가 남는데"));
    }

    // ---- 부딪히는 조건 ----

    [Fact]
    public void DiagnosticModel_HasAGroupForTheCapAndForTheTenureOrder_WithConcreteTexts()
    {
        var built = RosterModel.Build(Request(), diagnosticMode: true);

        var labels = built.Groups.Values.ToList();
        Assert.Contains("1팀 직원의 밤 근무 한 달 7회 이하", labels);
        var order = Assert.Single(labels, l => l.StartsWith("1팀 추가 밤 근무자의 근속 순서"));
        Assert.Contains("'1팀-1' 90개월", order);
        Assert.Contains("'1팀-5' 50개월", order);
    }

    [Fact]
    public void Conflicts_NameTheTenureOrderAndTheCapAmongTheConditionsThatCannotHoldTogether()
    {
        var request = Request();
        var built = RosterModel.Build(request, diagnosticMode: true);
        built.Model.AddAssumptions(built.Groups.Keys.ToList());
        int days = built.DaysInMonth;

        // 근속이 긴 3번은 밤 근무를 하고 짧은 4번은 하지 않는 근무표를 요구하면, 그 조건과 근속 순서가 부딪힌다.
        built.Model.Add(Nights(built, 3, days) >= 1);
        built.Model.Add(Nights(built, 4, days) == 0);
        var solver = new CpSolver { StringParameters = "num_workers:1 max_time_in_seconds:60" };
        Assert.Equal(CpSolverStatus.Infeasible, solver.Solve(built.Model));
        var core = solver.SufficientAssumptionsForInfeasibility().ToHashSet();
        Assert.Contains(built.Groups, g => core.Contains(g.Key.GetIndex()) && g.Value.StartsWith("1팀 추가 밤 근무자의 근속 순서"));

        // 8회를 요구하면 7회 제한과 부딪힌다.
        var capped = RosterModel.Build(request, diagnosticMode: true);
        capped.Model.AddAssumptions(capped.Groups.Keys.ToList());
        capped.Model.Add(Nights(capped, 3, days) >= 8);
        var second = new CpSolver { StringParameters = "num_workers:1 max_time_in_seconds:60" };
        Assert.Equal(CpSolverStatus.Infeasible, second.Solve(capped.Model));
        var core2 = second.SufficientAssumptionsForInfeasibility().ToHashSet();
        Assert.Contains(capped.Groups, g => core2.Contains(g.Key.GetIndex()) && g.Value == "1팀 직원의 밤 근무 한 달 7회 이하");
    }
}

using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 휴무 기준(토요일과 일요일 수 + 1일)과 휴무 기준 완화: 수치, 시도 순서, 모델, 규칙 검사기, 사전 점검, 이월과 미리 보기.
/// 한 팀 5명의 2026년 5월은 휴무 합계가 53일이라 기준 11일 × 5명 = 55일에 2일 모자라는 달이다(토·일 10일).
/// </summary>
public class OffDayRelaxationTests
{
    private const int Year = 2026;
    private const int May = 5;
    private const int Basis = 11; // 2026년 5월: 토요일 5 + 일요일 5 + 1

    // 한 팀: 리더 1명, 신규 1명, 일반 3명. 근속은 모두 같아 순서가 없다.
    private static List<StaffMemberEntity> OneTeam(int count = 5)
    {
        var staff = new List<StaffMemberEntity>();
        for (uint id = 1; id <= count; id++)
        {
            var role = id == 1 ? NurseRole.Leader : id == 2 ? NurseRole.Newbie : NurseRole.General;
            staff.Add(new StaffMemberEntity { Id = id, Name = $"직원{id}", Role = role, TeamId = 1, MaxConsecutiveDays = 4, TenureMonths = 24 });
        }

        return staff;
    }

    private static List<StaffMemberEntity> TwoTeams(int perTeam)
    {
        var staff = new List<StaffMemberEntity>();
        uint id = 1;
        foreach (int team in new[] { 1, 2 })
        {
            for (int k = 0; k < perTeam; k++)
            {
                var role = k == 0 ? NurseRole.Leader : k == 1 ? NurseRole.Newbie : NurseRole.General;
                staff.Add(new StaffMemberEntity { Id = id++, Name = $"{team}팀-{k}", Role = role, TeamId = team, MaxConsecutiveDays = 4, TenureMonths = 24 });
            }
        }

        return staff;
    }

    private static ScheduleRequest Request(
        List<StaffMemberEntity> staff,
        int month = May,
        bool allowed = false,
        RelaxationKind first = RelaxationKind.OffDayDeviation,
        int limit = 1,
        int seed = 5) => new()
    {
        Year = Year,
        Month = month,
        StaffMembers = staff,
        LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
        Options = new GenerationOptions
        {
            Workers = 1,
            FixedSeed = seed,
            FairnessBudget = 0.05,
            Relaxation = new RelaxationOptions { Allowed = allowed, First = first, OffDayLimit = limit },
        },
    };

    private static int OffDays(ScheduleResult result, uint id) => result.Assignments[id].Values.Count(ShiftCodes.IsOff);

    private static int MidCount(ScheduleResult result) => result.Assignments.Values.Sum(days => days.Values.Count(code => code == ShiftCodes.Mid));

    private static ScheduleResult Solve(ScheduleRequest request)
    {
        var result = new CpSatSchedulerEngine().GenerateSchedule(request);
        Assert.True(result.IsFeasible, result.ErrorMessage + string.Join(" | ", result.DiagnosticBottlenecks));
        return result;
    }

    // ---- 수치 ----

    [Theory]
    [InlineData(2026, 5, 10)]
    [InlineData(2026, 1, 9)]
    [InlineData(2026, 2, 8)]
    [InlineData(2026, 6, 8)]
    public void WeekendDays_CountsSaturdaysAndSundays_AndTheBasisAddsOne(int year, int month, int weekends)
    {
        Assert.Equal(weekends, RosterMath.WeekendDays(year, month));
        Assert.Equal(weekends + 1, RosterMath.OffDayBasis(year, month));
    }

    [Fact]
    public void PlanOffDays_SurplusMonthsSpreadTheExtraEvenly_AndNeverAskForRelaxation()
    {
        // 두 팀 10명 2026년 5월: 휴무 합계 115일, 기준 합 110일 → 한 사람당 11~12일.
        var plan = RosterMath.PlanOffDays(Year, May, 10, 2, RelaxationStage.None);
        Assert.Equal((Basis, 11, 12, 0, true), (plan.Basis, plan.Min, plan.Max, plan.Shortfall, plan.IsAchievable));
        Assert.Equal(RosterMath.OffDaysRange(Year, May, 10, 2), (plan.Min, plan.Max)); // 남는 달은 2.0.0과 같은 범위
    }

    [Fact]
    public void PlanOffDays_ShortMonthNeedsTheDeviationOrTheMidRemoval()
    {
        // 한 팀 5명 5월: 휴무 합계 53일, 기준 합 55일 → 2일 모자란다.
        var strict = RosterMath.PlanOffDays(Year, May, 5, 1, RelaxationStage.None);
        Assert.Equal((2, false), (strict.Shortfall, strict.IsAchievable));

        var oneDay = RosterMath.PlanOffDays(Year, May, 5, 1, new RelaxationStage(false, 1));
        Assert.Equal((Basis - 1, Basis, 2, true, 2), (oneDay.Min, oneDay.Max, oneDay.Shortfall, oneDay.IsAchievable, oneDay.MinReducedPeople));

        var twoDays = RosterMath.PlanOffDays(Year, May, 5, 1, new RelaxationStage(false, 2));
        Assert.Equal(1, twoDays.MinReducedPeople); // 한 사람이 2일 줄이면 된다

        var noMid = RosterMath.PlanOffDays(Year, May, 5, 1, new RelaxationStage(true, 0));
        Assert.Equal((0, true, 12, 13), (noMid.Shortfall, noMid.IsAchievable, noMid.Min, noMid.Max)); // 합계 62일을 5명에게 고르게(12.4일)
    }

    [Fact]
    public void TotalWorkingShifts_DropsTheMidShiftsWhenTheyAreRemoved()
    {
        Assert.Equal(3 * 31 + 9, RosterMath.TotalWorkingShifts(Year, May, 1));
        Assert.Equal(3 * 31, RosterMath.TotalWorkingShifts(Year, May, 1, removeMid: true));
    }

    // ---- 시도 순서 ----

    [Fact]
    public void Planner_NoShortfall_OnlyTriesWithoutRelaxation_AndTheConsecutiveRelaxationWhenAllowed()
    {
        // 휴무 합계가 모자라지 않은 달에는 휴무 줄이기와 M 없애기가 없고, 허락했으면 연속 근무일 늘리기가 완화 없음 뒤에 하나 더 있다.
        Assert.Equal([RelaxationStage.None], RelaxationPlanner.FeasibleStages(Request(TwoTeams(5))));
        var request = Request(TwoTeams(5), allowed: true);
        var expected = new[] { RelaxationStage.None, new RelaxationStage(false, 0, RelaxRun: true) };
        Assert.Equal(expected, RelaxationPlanner.FeasibleStages(request));
        Assert.Equal(expected, RelaxationPlanner.Attempts(request).ToList());
    }

    [Fact]
    public void Planner_NotAllowed_ShortMonthHasNoStage()
    {
        Assert.Empty(RelaxationPlanner.FeasibleStages(Request(OneTeam())));
        Assert.Equal(RelaxationStage.None, RelaxationPlanner.Loosest(Request(OneTeam())));
    }

    [Fact]
    public void Planner_FollowsTheFirstRelaxationSetting_AndSkipsTheCombinationOnceOneAlreadyFixesIt()
    {
        // 우선순위는 먼저 쓸 완화 다음 기본 순서(휴무 줄이기, 연속 근무일 늘리기, M 없애기)다. 한 개씩, 두 개씩 묶는 순서로 시도한다.
        // 연속 근무일 늘리기만으로는 합계를 메우지 못하고, 둘 다 쓰는 단계는 M 없애기만으로 메워지므로 없다.
        var deviationFirst = RelaxationPlanner.FeasibleStages(Request(OneTeam(), allowed: true, first: RelaxationKind.OffDayDeviation));
        Assert.Equal(
            [new RelaxationStage(false, 1), new RelaxationStage(true, 0), new RelaxationStage(false, 1, RelaxRun: true), new RelaxationStage(true, 0, RelaxRun: true)],
            deviationFirst);

        var midFirst = RelaxationPlanner.FeasibleStages(Request(OneTeam(), allowed: true, first: RelaxationKind.MidRemoval));
        Assert.Equal(
            [new RelaxationStage(true, 0), new RelaxationStage(false, 1), new RelaxationStage(true, 0, RelaxRun: true), new RelaxationStage(false, 1, RelaxRun: true)],
            midFirst);

        var runFirst = RelaxationPlanner.FeasibleStages(Request(OneTeam(), allowed: true, first: RelaxationKind.ConsecutiveDays));
        Assert.Equal(
            [new RelaxationStage(false, 1), new RelaxationStage(true, 0), new RelaxationStage(false, 1, RelaxRun: true), new RelaxationStage(true, 0, RelaxRun: true)],
            runFirst);
    }

    [Fact]
    public void Planner_UsesBothRelaxationsLast_WhenNeitherAloneFillsTheShortfall()
    {
        // 두 팀 8명(한 팀 4명) 2월: 휴무 합계 48일, 기준 합 72일 → 24일 모자란다. 한도 2일이면 휴무 줄이기만으로는 16일, M 없애기만으로는 한도가 0이라 메우지 못하고(56일 < 72일), 둘을 함께 쓰면 메운다.
        var request = Request(TwoTeams(4), month: 2, allowed: true, limit: 2);
        Assert.Equal([new RelaxationStage(true, 2), new RelaxationStage(true, 2, RelaxRun: true)], RelaxationPlanner.FeasibleStages(request));

        // M을 없애도 16일이 모자라고 한 사람이 2일씩 줄이면 8명 모두가 줄어야 한다.
        Assert.Equal([new RelaxationStage(true, 2, 8), new RelaxationStage(true, 2, 8, RelaxRun: true)], RelaxationPlanner.Attempts(request).ToList());
    }

    [Fact]
    public void Planner_TriesTheSmallestLargestCutFirst_ThenTheFewestPeople()
    {
        var attempts = RelaxationPlanner.Attempts(Request(OneTeam(), allowed: true, limit: 2)).ToList();

        // 2일 모자란다. 줄임 상한 1일: 2명이 1일씩. 상한 2일: 가장 큰 줄임이 2일이려면 1명뿐이다. 그 뒤가 M 없애기다.
        // 연속 근무일 늘리기가 든 시도는 그 뒤에 같은 순서로 이어진다.
        Assert.Equal(
            [
                new RelaxationStage(false, 1, 2), new RelaxationStage(false, 2, 1), new RelaxationStage(true, 0),
                new RelaxationStage(false, 1, 2, RelaxRun: true), new RelaxationStage(false, 2, 1, RelaxRun: true), new RelaxationStage(true, 0, RelaxRun: true),
            ],
            attempts);
    }

    [Fact]
    public void Planner_WithLimitThree_NeverTriesACutLargerThanTheShortfall()
    {
        // 모자람이 2일이면 한 사람이 3일을 줄일 일이 없으므로 줄임 상한 3의 시도는 없다.
        var attempts = RelaxationPlanner.Attempts(Request(OneTeam(), allowed: true, limit: 3)).Where(a => a is { RemoveMid: false, RelaxRun: false }).ToList();
        Assert.Equal([new RelaxationStage(false, 1, 2), new RelaxationStage(false, 2, 1)], attempts);
    }

    // ---- 엔진: 완화 없이는 만들지 않고, 완화하면 쓴 것을 알린다 ----

    [Fact]
    public void Engine_ShortMonthWithoutPermission_IsRefusedBeforeSolving_AndSaysHowToRelax()
    {
        var result = new CpSatSchedulerEngine().GenerateSchedule(Request(OneTeam()));

        Assert.False(result.IsFeasible);
        Assert.True(result.PreCheckFailed);
        Assert.Null(result.Relaxation);
        var issue = Assert.Single(result.DiagnosticBottlenecks, text => text.Contains("[휴무 기준 미달]"));
        Assert.Contains("부족 2일", issue);
        Assert.Contains("휴무 기준 완화를 켜거나", issue);
    }

    [Fact]
    public void Engine_OffDayDeviationFirst_ReducesAsFewPeopleAsPossible_AndKeepsEveryOtherRule()
    {
        var staff = OneTeam();
        var result = Solve(Request(staff, allowed: true));

        Assert.NotNull(result.Relaxation);
        Assert.False(result.Relaxation!.MidRemoved);
        Assert.Equal(2, result.Relaxation.OffDayReductions.Count); // 2일 모자라고 한도가 1일이라 두 사람이 1일씩
        Assert.All(result.Relaxation.OffDayReductions.Values, days => Assert.Equal(1, days));
        foreach (var s in staff)
        {
            int expected = result.Relaxation.OffDayReductions.TryGetValue(s.Id, out int cut) ? Basis - cut : Basis;
            Assert.Equal(expected, OffDays(result, s.Id));
        }

        Assert.Equal(9, MidCount(result)); // M은 그대로
        Assert.DoesNotContain(result.Warnings, w => w.IsHardViolation);
    }

    [Fact]
    public void Engine_WithAHigherLimit_StillCutsOneDayEachWhenThatSuffices()
    {
        // 한도 2·3일은 상한일 뿐이다. 1일씩 줄여 메울 수 있으면 아무도 2일을 줄이지 않는다.
        foreach (int limit in new[] { 2, 3 })
        {
            var result = Solve(Request(OneTeam(), allowed: true, limit: limit));

            Assert.Equal(2, result.Relaxation!.OffDayReductions.Count);
            Assert.All(result.Relaxation.OffDayReductions.Values, days => Assert.Equal(1, days));
        }
    }

    [Fact]
    public void Engine_ARelaxedMonth_StillGuaranteesTheNextMonth_WhenThatIsPossible()
    {
        var result = Solve(Request(OneTeam(), allowed: true));

        Assert.NotNull(result.Relaxation);
        Assert.False(result.NextMonthNotGuaranteed);
    }

    [Fact]
    public void Engine_WhenNoAttemptCanContinueIntoTheNextMonth_FallsBackInTheSameOrder_AndSaysSo()
    {
        // 6월 1일(월요일)에는 4명이 일해야 하는데 5명 중 2명이 그날 쉬기를 원하면 이어 갈 수 없다. 모든 시도가 미리 보기에서 막힌 뒤에만 미리 보기 없이 다시 풀고,
        // 시도 순서는 그대로여서 첫 시도(두 사람이 1일씩 줄임)가 쓰인다.
        var request = Request(OneTeam(), allowed: true);
        request.WantedRequests = [.. new uint[] { 3, 4 }.Select(id => new WantedOffEntity { StaffMemberId = id, Year = Year, Month = 6, Day = 1 })];

        var result = Solve(request);

        Assert.True(result.NextMonthNotGuaranteed);
        Assert.False(result.Relaxation!.MidRemoved);
        Assert.Equal(2, result.Relaxation.OffDayReductions.Count);
        Assert.All(result.Relaxation.OffDayReductions.Values, days => Assert.Equal(1, days));
    }

    [Fact]
    public void Engine_MidRemovalFirst_RemovesEveryMidShiftAndKeepsEveryoneAtTheBasisOrAbove()
    {
        var staff = OneTeam();
        var result = Solve(Request(staff, allowed: true, first: RelaxationKind.MidRemoval));

        Assert.True(result.Relaxation!.MidRemoved);
        Assert.Empty(result.Relaxation.OffDayReductions);
        Assert.Equal(0, MidCount(result));
        var offs = staff.Select(s => OffDays(result, s.Id)).ToList();
        Assert.All(offs, off => Assert.True(off >= Basis));
        Assert.True(offs.Max() - offs.Min() <= 1);
        Assert.Equal(5 * 31 - 3 * 31, offs.Sum()); // M이 없는 만큼 휴무가 늘어난다
        Assert.DoesNotContain(result.Warnings, w => w.IsHardViolation);
    }

    [Fact]
    public void Engine_SurplusMonth_NeverRelaxes_EvenWhenAllowed()
    {
        var result = Solve(Request(TwoTeams(5), allowed: true));

        Assert.Null(result.Relaxation);
        Assert.Equal(9, MidCount(result));
        Assert.All(TwoTeams(5), s => Assert.True(OffDays(result, s.Id) is 11 or 12));
    }

    [Fact]
    public void Engine_FindsNoRosterAndStillNamesTheConflict_WhenRelaxationCannotHelp()
    {
        // 휴무 합계와 상관없는 이유(리더 연속 근무일 1일)로 만들 수 없는 입력은 완화를 허락해도 만들 수 없고, 완화했다고 알리지도 않는다.
        var staff = OneTeam();
        staff[0].MaxConsecutiveDays = 1;
        var result = new CpSatSchedulerEngine().GenerateSchedule(Request(staff, allowed: true));

        Assert.False(result.IsFeasible);
        Assert.Null(result.Relaxation);
    }

    // ---- 모델 ----

    private static bool IsSolvable(RosterModel built, params BoundedLinearExpression[] extra)
    {
        var copy = new CpModel();
        copy.Model.MergeFrom(built.Model.Model);
        foreach (var e in extra)
        {
            copy.Add(e);
        }

        var status = new CpSolver { StringParameters = "num_workers:1 max_time_in_seconds:60 random_seed:1" }.Solve(copy);
        Assert.True(status is CpSolverStatus.Feasible or CpSolverStatus.Optimal or CpSolverStatus.Infeasible, $"solver status {status}");
        return status is CpSolverStatus.Feasible or CpSolverStatus.Optimal;
    }

    private static LinearExpr Off(RosterModel built, uint id) =>
        LinearExpr.Sum(Enumerable.Range(1, built.DaysInMonth).Select(d => built.X[(id, d, ShiftCodes.Off)]));

    [Fact]
    public void Model_WithoutRelaxation_ForbidsEveryoneBelowTheBasis_AndTheShortMonthHasNoRoster()
    {
        var built = RosterModel.Build(Request(OneTeam(), allowed: false), diagnosticMode: false);
        Assert.False(IsSolvable(built)); // 합계 53일로는 모두 11일을 쉴 수 없다

        // 남는 달에서는 기준 미만으로 쉬는 사람을 만들 수 없다.
        var surplus = RosterModel.Build(Request(TwoTeams(5)), diagnosticMode: false);
        Assert.True(IsSolvable(surplus));
        Assert.False(IsSolvable(surplus, Off(surplus, 3) <= Basis - 1));
        Assert.False(IsSolvable(surplus, Off(surplus, 3) >= 13));
    }

    [Fact]
    public void Model_DeviationStage_LimitsEachPersonsDaysBelowTheBasis()
    {
        var request = Request(OneTeam(), allowed: true, limit: 2);
        var one = RosterModel.Build(request, diagnosticMode: false, stage: new RelaxationStage(false, 1));
        Assert.True(IsSolvable(one, Off(one, 3) == Basis - 1));
        Assert.False(IsSolvable(one, Off(one, 3) == Basis - 2)); // 한도 1일

        var two = RosterModel.Build(request, diagnosticMode: false, stage: new RelaxationStage(false, 2));
        Assert.True(IsSolvable(two, Off(two, 3) == Basis - 2));
        Assert.False(IsSolvable(two, Off(two, 3) == Basis - 3));
        Assert.False(IsSolvable(two, Off(two, 3) >= Basis + 1)); // 합계가 모자라 기준보다 많이 쉴 수 없다
    }

    [Fact]
    public void Model_DeviationStage_CapsTheNumberOfReducedPeople()
    {
        var request = Request(OneTeam(), allowed: true, limit: 2);
        var atMostOne = RosterModel.Build(request, diagnosticMode: false, stage: new RelaxationStage(false, 2, 1));
        Assert.True(IsSolvable(atMostOne, Off(atMostOne, 3) == Basis - 2));
        Assert.False(IsSolvable(atMostOne, Off(atMostOne, 3) == Basis - 1, Off(atMostOne, 4) == Basis - 1)); // 두 사람이 1일씩은 한 사람 상한을 넘는다

        var atMostTwo = RosterModel.Build(request, diagnosticMode: false, stage: new RelaxationStage(false, 2, 2));
        Assert.True(IsSolvable(atMostTwo, Off(atMostTwo, 3) == Basis - 1, Off(atMostTwo, 4) == Basis - 1));
    }

    [Fact]
    public void Model_MidRemoval_ForbidsEveryMidShiftThisMonth_ButNotInTheNextMonthsLookaheadDays()
    {
        // 남는 달(두 팀 10명)에 M 없애기 단계를 직접 걸어 M 제약만 본다.
        var request = Request(TwoTeams(5));
        var built = RosterModel.Build(request, diagnosticMode: false, lookaheadDays: 5, new RelaxationStage(true, 0));
        int days = built.DaysInMonth;
        LinearExpr Mids(int day) => LinearExpr.Sum(request.WorkingStaff.Select(s => built.X[(s.Id, day, ShiftCodes.Mid)]));

        // 5월 1일은 금요일이라 M이 없는 달에는 0명이어야 한다.
        Assert.True(IsSolvable(built, Mids(1) == 0));
        Assert.False(IsSolvable(built, Mids(1) == 1));

        // 미리 보는 6월 1일(월요일)은 다음 달 달력의 M을 그대로 요구한다.
        Assert.True(IsSolvable(built, Mids(days + 1) == 1));
        Assert.False(IsSolvable(built, Mids(days + 1) == 0));
    }

    [Fact]
    public void Model_WithoutMidRemoval_KeepsTheMidShiftOnMondaysAndFridays()
    {
        var request = Request(TwoTeams(5));
        var built = RosterModel.Build(request, diagnosticMode: false);
        LinearExpr Mids(int day) => LinearExpr.Sum(request.WorkingStaff.Select(s => built.X[(s.Id, day, ShiftCodes.Mid)]));

        Assert.True(IsSolvable(built, Mids(1) == 1));
        Assert.False(IsSolvable(built, Mids(1) == 0));
    }

    // ---- 규칙 검사기 ----

    private static List<ValidationWarning> Validate(ScheduleRequest request, ScheduleResult result, RosterRelaxation? relaxation, RosterRuleSet rules = RosterRuleSet.Current, bool saved = false) =>
        RosterValidator.ValidateRoster(
            request.Year, request.Month, request.WorkingStaff, result.Assignments, rules, request.WantedRequests,
            request.LeaderNightDelegates, request.Carryover, request.Teams, savedRoster: saved, relaxation: relaxation);

    private static List<string> Hard(IEnumerable<ValidationWarning> warnings) =>
        [.. warnings.Where(w => w.IsHardViolation).Select(w => w.RuleName).Distinct().Order()];

    [Fact]
    public void Validator_AcceptsTheRelaxedRosterOnlyWithItsRecord()
    {
        var request = Request(OneTeam(), allowed: true);
        var result = Solve(request);

        Assert.Empty(Hard(Validate(request, result, result.Relaxation, saved: true)));

        var without = Validate(request, result, relaxation: null, saved: true);
        Assert.Equal([RosterValidator.OffDayBasisRule], Hard(without));
        Assert.Equal(result.Relaxation!.OffDayReductions.Keys.Order(), without.Where(w => w.IsHardViolation).Select(w => w.StaffMemberId!.Value).Order());
        Assert.All(without.Where(w => w.IsHardViolation), w => Assert.Contains("못 미칩니다", w.Message));
    }

    [Fact]
    public void Validator_RefusesMoreDaysBelowTheBasisThanTheRecordAllows()
    {
        var request = Request(OneTeam(), allowed: true);
        var result = Solve(request);
        var (id, _) = result.Relaxation!.OffDayReductions.First();

        // 기록에는 한 사람이 1일만 줄였다고 되어 있는데 그 사람의 휴무를 하루 더 줄인 근무표(낮 근무로 바꿈).
        int off = result.Assignments[id].First(pair => pair.Value == ShiftCodes.Off).Key;
        result.Assignments[id][off] = ShiftCodes.Day;
        var warnings = Validate(request, result, result.Relaxation, saved: true);

        var violation = Assert.Single(warnings, w => w.RuleName == RosterValidator.OffDayBasisRule && w.StaffMemberId == id);
        Assert.Contains("완화한 기록(1일)보다 더 적습니다", violation.Message);
    }

    [Fact]
    public void Validator_RefusesAnyoneAboveTheBasisInAShortMonth_AndAReductionPastTheLimit()
    {
        var request = Request(OneTeam(), allowed: true);
        var result = Solve(request);

        // 합계가 모자란 달에는 기준보다 많이 쉬는 사람이 없다: 한 사람의 근무를 휴무로 바꾸면 위반이다.
        uint worker = request.WorkingStaff.First(s => !result.Relaxation!.OffDayReductions.ContainsKey(s.Id)).Id;
        int workDay = result.Assignments[worker].First(pair => pair.Value == ShiftCodes.Day).Key;
        result.Assignments[worker][workDay] = ShiftCodes.Off;
        Assert.Contains(RosterValidator.OffDayEvenRule, Hard(Validate(request, result, result.Relaxation)));

        // 한도(1일)를 넘은 기록은 그 사실만으로 위반이다.
        var tooMuch = new RosterRelaxation(false, new Dictionary<uint, int> { [worker] = 2 }, offDayLimit: 1);
        Assert.Contains(RosterValidator.OffDayLimitRule, Hard(Validate(request, result, tooMuch)));
    }

    [Fact]
    public void Validator_MidRemovedMonth_AcceptsNoMid_AndRejectsAnyMid()
    {
        var request = Request(OneTeam(), allowed: true, first: RelaxationKind.MidRemoval);
        var result = Solve(request);

        Assert.Empty(Hard(Validate(request, result, result.Relaxation, saved: true)));

        // 기록 없이 보면 월·금 M이 빠진 위반이다.
        var without = Validate(request, result, relaxation: null, saved: true);
        Assert.Contains("M 근무(월·금) 인원", Hard(without));
        Assert.Equal(9, without.Count(w => w.RuleName == "M 근무(월·금) 인원"));

        // 기록이 있는데 M이 있으면 위반이다.
        var (person, midDay) = request.WorkingStaff
            .SelectMany(s => Enumerable.Range(1, 31).Where(d => RosterMath.IsMidShiftDay(Year, May, d) && result.Assignments[s.Id][d] == ShiftCodes.Off).Select(d => (s.Id, d)))
            .First();
        result.Assignments[person][midDay] = ShiftCodes.Mid;
        var extra = Validate(request, result, result.Relaxation, saved: true);
        Assert.Contains(extra, w => w.RuleName == "M 근무가 없는 달" && w.Day == midDay);
    }

    [Fact]
    public void Validator_Legacy_KeepsTheOldOffDayRule_AndIgnoresTheRelaxationRecord()
    {
        var request = Request(OneTeam(), allowed: true);
        var result = Solve(request);

        // 옛 규칙은 합계를 고르게 나눈 범위(10~11일)만 본다. 기준 11일에 못 미치는 사람이 있어도 위반이 아니다.
        Assert.Empty(Hard(Validate(request, result, relaxation: null, rules: RosterRuleSet.Legacy, saved: true)));
        Assert.Empty(Hard(Validate(request, result, result.Relaxation, rules: RosterRuleSet.Legacy, saved: true)));
        Assert.Equal([RosterValidator.OffDayBasisRule], Hard(Validate(request, result, relaxation: null, rules: RosterRuleSet.Current, saved: true)));

        // 옛 규칙의 범위를 벗어나면 그대로 위반이다.
        uint person = request.WorkingStaff.First(s => s.Role == NurseRole.General && !result.Relaxation!.OffDayReductions.ContainsKey(s.Id)).Id;
        result.Assignments[person][result.Assignments[person].First(pair => pair.Value == ShiftCodes.Day).Key] = ShiftCodes.Off;
        result.Assignments[person][result.Assignments[person].First(pair => pair.Value == ShiftCodes.Evening).Key] = ShiftCodes.Off;
        Assert.Contains(RosterValidator.OffDayEvenRule, Hard(Validate(request, result, null, RosterRuleSet.Legacy, saved: true)));
    }

    [Fact]
    public void Validator_ImportedRosterWithoutARecord_IsHeldToTheBasis()
    {
        var request = Request(TwoTeams(5));
        var result = Solve(request);

        Assert.Empty(Hard(Validate(request, result, relaxation: null, saved: true)));

        // 한 사람의 휴무를 낮 근무로 바꿔 휴무가 기준 11일 아래(10일)가 되면 기록이 없으므로 위반이다.
        // 솔버가 플랫폼마다 다른 근무표를 내므로, 그 사람의 휴무가 몇 일이든 정확히 10일이 될 때까지 바꾼다.
        uint person = request.WorkingStaff.First(s => s.Role == NurseRole.General).Id;
        while (result.Assignments[person].Count(pair => ShiftCodes.IsOff(pair.Value)) > 10)
        {
            int offDay = result.Assignments[person].First(pair => pair.Value == ShiftCodes.Off).Key;
            result.Assignments[person][offDay] = ShiftCodes.Day;
        }
        var warnings = Validate(request, result, null, saved: true);

        var violation = Assert.Single(warnings, w => w.RuleName == RosterValidator.OffDayBasisRule && w.StaffMemberId == person);
        Assert.Contains("휴무 기준 11일(토·일 10일 + 1일)에 못 미칩니다", violation.Message);
    }

    // ---- 사전 점검 ----

    [Fact]
    public void PreValidate_ShortMonth_BlocksUnlessRelaxationIsAllowed_AndNeverBlocksASolvableInput()
    {
        var strict = InfeasibilityDiagnostics.PreValidate(Request(OneTeam()));
        Assert.False(strict.IsValid);
        Assert.Single(strict.Issues, issue => issue.StartsWith("[휴무 기준 미달]"));

        // 허락하면 해결할 수 있는 입력은 막지 않고, 위 엔진 시험이 실제로 만든다.
        Assert.True(InfeasibilityDiagnostics.PreValidate(Request(OneTeam(), allowed: true)).IsValid);
        Assert.True(InfeasibilityDiagnostics.PreValidate(Request(OneTeam(), allowed: true, first: RelaxationKind.MidRemoval)).IsValid);
    }

    [Fact]
    public void PreValidate_SurplusMonth_NeverMentionsTheBasis()
    {
        Assert.DoesNotContain(InfeasibilityDiagnostics.PreValidate(Request(TwoTeams(5))).Issues, issue => issue.Contains("휴무 기준"));
    }

    [Fact]
    public void PreValidate_ReportsWhenEvenBothRelaxationsCannotFillTheShortfall()
    {
        // 두 팀 8명 2월: 24일 모자라고 M 없애기 8일 + 한도 1일 × 8명 = 16일로는 8일이 남는다.
        var issues = InfeasibilityDiagnostics.PreValidate(Request(TwoTeams(4), month: 2, allowed: true)).Issues;

        var issue = Assert.Single(issues, text => text.StartsWith("[휴무 기준 완화로도 부족]"));
        Assert.Contains("8일이 모자랍니다", issue);
        Assert.Contains("한 사람당 최대 1일", issue);
    }

    [Fact]
    public void PreValidate_ABiggerLimitMakesTheSameMonthSolvableOnPaper()
    {
        var issues = InfeasibilityDiagnostics.PreValidate(Request(TwoTeams(4), month: 2, allowed: true, limit: 3)).Issues;
        Assert.DoesNotContain(issues, text => text.StartsWith("[휴무 기준"));
    }

    private static List<string> ConflictsFor(RelaxationKind first, int limit = 1, int wishedDays = 14)
    {
        var request = Request(OneTeam(), allowed: true, first: first, limit: limit);
        request.WantedRequests = [.. Enumerable.Range(1, wishedDays).Select(d => new WantedOffEntity { StaffMemberId = 3, Year = Year, Month = May, Day = d })];
        return CpSatSchedulerEngine.FindConflicts(request, CancellationToken.None);
    }

    [Fact]
    public void FindConflicts_NamesTheBasisAsAConditionOnEveryone()
    {
        // 완화로 메워지는 입력에서 휴무가 허용한 범위(12~13일)보다 많은 희망 휴무가 부딪히면 원인에 휴무 기준이 들어간다.
        var conflicts = ConflictsFor(RelaxationKind.OffDayDeviation);

        Assert.Contains(conflicts, text => text.Contains("직원3") && text.Contains("희망 휴무"));
        Assert.Contains(conflicts, text => text.Contains("직원3") && text.Contains("토·일 10일 + 1일"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void FindConflicts_DoesNotDependOnWhichRelaxationComesFirst(int limit)
    {
        // 진단은 허락한 완화를 모두 합친 모델로 하므로 먼저 쓸 완화 설정이 결과를 바꾸지 않는다.
        Assert.Equal(ConflictsFor(RelaxationKind.OffDayDeviation, limit), ConflictsFor(RelaxationKind.MidRemoval, limit));
        Assert.Equal(RelaxationPlanner.Loosest(Request(OneTeam(), allowed: true, first: RelaxationKind.OffDayDeviation, limit: limit)),
                     RelaxationPlanner.Loosest(Request(OneTeam(), allowed: true, first: RelaxationKind.MidRemoval, limit: limit)));
    }

    [Fact]
    public void FindConflicts_UnionModel_AllowsAnyRelaxedShapeButNotAnImpossibleOne()
    {
        // 합집합 모델: 한 사람의 휴무를 기준 − 한도(10일)까지 줄이는 것도, M 없는 12~13일도 모두 풀린다. 한도 밖(9일)은 아니다.
        var request = Request(OneTeam(), allowed: true);
        var built = RosterModel.Build(request, diagnosticMode: true, lookaheadDays: 0, stage: RelaxationPlanner.Loosest(request));
        built.Model.AddAssumptions(built.Groups.Keys.ToList());
        Assert.True(IsSolvable(built, Off(built, 3) == Basis - 1));
        Assert.True(IsSolvable(built, Off(built, 3) == 13));
        Assert.False(IsSolvable(built, Off(built, 3) == Basis - 2));
        Assert.True(IsSolvable(built, built.X[(3, 1, ShiftCodes.Mid)] == 1)); // 5월 1일은 금요일: M이 있어도 없어도 된다
    }

    // ---- 불러온 근무표의 완화 추정 ----

    private static RosterRelaxation Infer(ScheduleRequest request, ScheduleResult result) =>
        RelaxationPlanner.Infer(request.Year, request.Month, request.WorkingStaff, result.Assignments, request.Teams);

    [Fact]
    public void Infer_ReadsTheDeviationAndTheMidRemovalBackFromTheRoster()
    {
        var request = Request(OneTeam(), allowed: true);
        var cut = Solve(request);
        var inferredCut = Infer(request, cut);
        Assert.Equal(cut.Relaxation!.OffDayReductions.OrderBy(p => p.Key), inferredCut.OffDayReductions.OrderBy(p => p.Key));
        Assert.False(inferredCut.MidRemoved);

        var noMidRequest = Request(OneTeam(), allowed: true, first: RelaxationKind.MidRemoval);
        var noMid = Solve(noMidRequest);
        var inferredMid = Infer(noMidRequest, noMid);
        Assert.True(inferredMid.MidRemoved);
        Assert.Empty(inferredMid.OffDayReductions);
        Assert.Empty(Hard(Validate(noMidRequest, noMid, inferredMid, saved: true)));
        Assert.Empty(Hard(Validate(request, cut, inferredCut, saved: true)));
    }

    [Fact]
    public void Infer_IsNothing_ForAMonthWhoseOffDaysAreNotShort()
    {
        var request = Request(TwoTeams(5), allowed: true);
        var result = Solve(request);

        Assert.True(Infer(request, result).IsNone);
    }

    [Fact]
    public void Infer_KeepsWhatBeyondTheLimitAsAWarning_AndIgnoresAPartialMidGap()
    {
        var request = Request(OneTeam(), allowed: true);
        var result = Solve(request);
        var (cutPerson, _) = result.Relaxation!.OffDayReductions.First();

        // 한 사람의 휴무를 3일 더 줄인다(기준 11일에서 4일 모자람). 한도 3일을 넘으므로 그 사람은 추정하지 않아 위반으로 남는다.
        foreach (var day in result.Assignments[cutPerson].Where(pair => pair.Value == ShiftCodes.Off).Select(pair => pair.Key).Take(3).ToList())
        {
            result.Assignments[cutPerson][day] = ShiftCodes.Day;
        }

        var inferred = Infer(request, result);
        Assert.DoesNotContain(cutPerson, inferred.OffDayReductions.Keys);
        Assert.Contains(RosterValidator.OffDayBasisRule, Hard(Validate(request, result, inferred, saved: true)));

        // M이 월·금 일부에만 없으면(M 하나가 남아 있으면) M 없애기로 보지 않는다.
        var noMidRequest = Request(OneTeam(), allowed: true, first: RelaxationKind.MidRemoval);
        var noMid = Solve(noMidRequest);
        Assert.True(Infer(noMidRequest, noMid).MidRemoved);
        var (person, midDay) = noMidRequest.WorkingStaff
            .SelectMany(m => Enumerable.Range(1, 31).Where(d => RosterMath.IsMidShiftDay(Year, May, d) && ShiftCodes.IsOff(noMid.Assignments[m.Id][d])).Select(d => (m.Id, d)))
            .First();
        noMid.Assignments[person][midDay] = ShiftCodes.Mid;
        Assert.False(Infer(noMidRequest, noMid).MidRemoved);
    }

    // ---- 시작 전 안내와 사전 점검 문구 ----

    [Fact]
    public void Preview_TellsTheShortfallAndTheOrder_OnlyWhenRelaxationWillBeUsed()
    {
        var text = ViewModels.Errors.RelaxationTexts.Preview(Request(OneTeam(), allowed: true));
        Assert.Contains("5월은 휴무가 2일 모자라(휴무 기준 11일 × 5명)", text);
        Assert.Contains("휴무 줄이기(한 사람당 최대 1일) → M 없애기(월·금 M 9회)", text);

        Assert.Contains("M 없애기(월·금 M 9회) → 휴무 줄이기", ViewModels.Errors.RelaxationTexts.Preview(Request(OneTeam(), allowed: true, first: RelaxationKind.MidRemoval)));
        Assert.Equal(string.Empty, ViewModels.Errors.RelaxationTexts.Preview(Request(OneTeam(), allowed: false)));
        Assert.Equal(string.Empty, ViewModels.Errors.RelaxationTexts.Preview(Request(TwoTeams(5), allowed: true)));
    }

    [Fact]
    public void PreValidate_DoesNotAdviseRaisingTheLimitWhenItIsAlreadyThree()
    {
        // 한 팀 4명 5월은 22일 모자라 M 없애기 9일 + 4명 × 한도로 메우려면 한도 3일(12일)로도 1일 모자란다.
        string Issue(int limit) => Assert.Single(InfeasibilityDiagnostics.PreValidate(Request(OneTeam(4), allowed: true, limit: limit)).Issues,
            text => text.StartsWith("[휴무 기준 완화로도 부족]"));

        Assert.Contains("설정의 휴무 줄이기 한도를 늘려 주세요", Issue(2));
        var atMax = Issue(3);
        Assert.DoesNotContain("한도를 늘려", atMax);
        Assert.Contains("이미 최대(3일)", atMax);
        Assert.Contains("1일이 모자랍니다", atMax);
    }

    // ---- 이월 ----

    [Fact]
    public void Carryover_StillAppliesInARelaxedMonth()
    {
        var staff = OneTeam();
        var request = Request(staff, allowed: true);
        // 직원 3은 전월 말에 밤 근무를 이틀 마쳤다: 1일과 2일은 쉬고, 이후 낮·저녁·M 근무 없이 휴무만 지나 밤 근무로 돌아오지 않는다.
        request.Carryover[3] = new PreviousMonthCarryover
        {
            StaffMemberId = 3, Last4DaysShifts = ["OFF", "OFF", "N", "N"], ConsecutiveWorkDaysAtMonthEnd = 2, ConsecutiveNightsAtMonthEnd = 2,
        };

        var result = Solve(request);

        string day1 = result.Assignments[3][1];
        Assert.True(day1 == ShiftCodes.Night || ShiftCodes.IsOff(day1));
        if (day1 != ShiftCodes.Night)
        {
            Assert.True(ShiftCodes.IsOff(result.Assignments[3][2])); // 밤 근무가 끝나면 이틀 휴무
        }

        Assert.DoesNotContain(result.Warnings, w => w.IsHardViolation);
        Assert.Empty(Hard(Validate(request, result, result.Relaxation, saved: true)));
    }

    // ---- 완화 기록 ----

    [Fact]
    public void Record_RoundTripsThroughItsText_AndSkipsWhatItDoesNotKnow()
    {
        var relaxation = new RosterRelaxation(true, new Dictionary<uint, int> { [12] = 2, [3] = 1 }, 3);
        Assert.Equal("m;off=3:1,12:2", relaxation.Encode());

        var read = RosterRelaxation.Parse("m;off=3:1,12:2;run=7:1");
        Assert.True(read.MidRemoved);
        Assert.Equal(new Dictionary<uint, int> { [3] = 1, [12] = 2 }, read.OffDayReductions.ToDictionary(p => p.Key, p => p.Value));
        Assert.Equal(RelaxationOptions.MaxOffDayLimit, read.OffDayLimit);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("zzz")]
    [InlineData("off=abc:1,3:x,-1:2;off=")]
    public void Record_ThatIsEmptyOrUnreadable_MeansNoRelaxation(string? text)
    {
        var read = RosterRelaxation.Parse(text);
        Assert.True(read.IsNone);
        Assert.Equal(string.Empty, read.Encode());
    }
}

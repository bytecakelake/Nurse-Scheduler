using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels.Errors;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 연속 근무일 늘리기(#48): 모델의 한도, 직원 한도, 4일 초과 최소화, 증명된 불가능에서만 쓰는 순서, 규칙 검사기의 기록, 월말 이월과 미리 보기,
/// 사전 점검, 설정 읽기, 불러오기 추정. 직원 6명 한 팀의 2026년 7월(휴무가 모자라지 않는 달)에서 1일에 일할 수 있는 사람이 부족하게 만든다:
/// 리더와 신규가 1일 희망 휴무이고, 나머지 일반 4명이 전월 말에 4일 연속 근무했으면 한도 안에서는 1일에 3명을 채울 수 없다.
/// 솔버가 낸 근무표의 모양(누가 1일에 어떤 근무인지)은 플랫폼마다 달라질 수 있어, 필요한 값은 실제 근무표에서 읽는다.
/// </summary>
public class ConsecutiveRelaxationTests
{
    private const int Year = 2026;
    private const int July = 7; // 1일 수요일, 토·일 8일이라 휴무 기준 9일, 휴무 합계 84일 ≥ 54일

    private static List<StaffMemberEntity> Team(int[]? limits = null)
    {
        var staff = new List<StaffMemberEntity>();
        for (uint id = 1; id <= 6; id++)
        {
            var role = id == 1 ? NurseRole.Leader : id == 2 ? NurseRole.Newbie : NurseRole.General;
            staff.Add(new StaffMemberEntity { Id = id, Name = $"직원{id}", Role = role, TeamId = 1, MaxConsecutiveDays = limits?[id - 1] ?? 4, TenureMonths = 24 });
        }

        return staff;
    }

    private static PreviousMonthCarryover Carry(uint id, int run) => new()
    {
        StaffMemberId = id,
        Last4DaysShifts = [ShiftCodes.Day, ShiftCodes.Day, ShiftCodes.Day, ShiftCodes.Day],
        ConsecutiveWorkDaysAtMonthEnd = run,
    };

    // 직원 3~6이 전월 말에 carriedRun일 연속 근무했고, 직원 1·2가 1일 희망 휴무다.
    private static ScheduleRequest Scenario(bool allowed, int carriedRun = 4, int[]? limits = null, RelaxationKind first = RelaxationKind.OffDayDeviation)
    {
        var staff = Team(limits);
        return new ScheduleRequest
        {
            Year = Year,
            Month = July,
            StaffMembers = staff,
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            WantedRequests = [.. new uint[] { 1, 2 }.Select(id => new WantedOffEntity { StaffMemberId = id, Year = Year, Month = July, Day = 1 })],
            Carryover = new uint[] { 3, 4, 5, 6 }.ToDictionary(id => id, id => Carry(id, carriedRun)),
            Options = new GenerationOptions
            {
                Workers = 1,
                FixedSeed = 5,
                FairnessBudget = 0.05,
                Relaxation = new RelaxationOptions { Allowed = allowed, First = first },
            },
        };
    }

    private static ScheduleResult Generate(ScheduleRequest request) => new CpSatSchedulerEngine().GenerateSchedule(request);

    private static List<ValidationWarning> Validate(ScheduleRequest request, ScheduleResult result, RosterRelaxation? relaxation, RosterRuleSet rules = RosterRuleSet.Current) =>
        RosterValidator.ValidateRoster(
            request.Year, request.Month, request.WorkingStaff, result.Assignments, rules, request.WantedRequests,
            request.LeaderNightDelegates, request.Carryover, request.Teams, savedRoster: true, relaxation: relaxation);

    private static List<ValidationWarning> RunViolations(IEnumerable<ValidationWarning> warnings) =>
        [.. warnings.Where(w => w.IsHardViolation && w.RuleName == "최대 연속 근무일")];

    private static int Longest(ScheduleRequest request, ScheduleResult result, uint id) =>
        RosterMath.LongestWorkRun(result.Assignments[id], DateTime.DaysInMonth(request.Year, request.Month),
            request.Carryover.TryGetValue(id, out var carry) ? carry.ConsecutiveWorkDaysAtMonthEnd : 0);

    // ---- 엔진: 증명된 불가능에서만 쓴다 ----

    [Fact]
    public void Engine_WithoutPermission_RefusesAndNamesTheRunLimitAsAConflict()
    {
        var result = Generate(Scenario(allowed: false));

        Assert.False(result.IsFeasible);
        Assert.Null(result.Relaxation);
        Assert.Contains(result.DiagnosticBottlenecks, text => text.Contains("연속 근무 최대 4일"));
    }

    [Fact]
    public void Engine_WhenARuleAbidingRosterExists_NeverRelaxes_EvenWhenAllowed()
    {
        var request = Scenario(allowed: true, carriedRun: 3); // 3일 연속이면 1일에 근무할 수 있다
        var result = Generate(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Null(result.Relaxation);
        Assert.All(request.WorkingStaff, s => Assert.True(Longest(request, result, s.Id) <= 4));
    }

    [Fact]
    public void Engine_ProvenInfeasible_RelaxesToTheSmallestRuns_AndTheValidatorNeedsTheRecord()
    {
        var request = Scenario(allowed: true);
        var result = Generate(request);

        Assert.True(result.IsFeasible, result.ErrorMessage + string.Join(" | ", result.DiagnosticBottlenecks));
        var runs = result.Relaxation!.RunLengths;

        // 1일에 일하는 3명(전월 말 4일 연속)이 5일째를 맡고, 그보다 길어지는 사람은 없다(4일을 넘는 날 수가 가장 적다).
        Assert.Equal(3, runs.Count);
        Assert.All(runs.Values, run => Assert.Equal(5, run));
        Assert.All(runs.Keys, id => Assert.Equal(ShiftCodes.Off, result.Assignments[id].GetValueOrDefault(2, ShiftCodes.Off)));
        Assert.All(request.WorkingStaff, s => Assert.True(Longest(request, result, s.Id) <= 5));

        Assert.Empty(RunViolations(Validate(request, result, result.Relaxation)));
        Assert.Equal(runs.Keys.Order(), RunViolations(Validate(request, result, relaxation: null)).Select(w => w.StaffMemberId!.Value).Order());
        Assert.Equal(runs.Keys.Order(), RunViolations(Validate(request, result, RosterRelaxation.None)).Select(w => w.StaffMemberId!.Value).Order());
    }

    [Fact]
    public void Engine_NeverRaisesTheLimitPastThirty()
    {
        // 전월 말에 30일 연속 근무했으면 늘린 한도에서도 1일은 휴무다. 직원 4명이 모두 그러면 1일에 3명을 채울 수 없다.
        var impossible = Generate(Scenario(allowed: true, carriedRun: RelaxationOptions.RelaxedConsecutiveDays));
        Assert.False(impossible.IsFeasible);
        Assert.Contains(impossible.DiagnosticBottlenecks, text => text.Contains($"연속 근무 최대 {RelaxationOptions.RelaxedConsecutiveDays}일"));

        // 29일 연속이면 1일이 30일째다.
        var request = Scenario(allowed: true, carriedRun: RelaxationOptions.RelaxedConsecutiveDays - 1);
        var result = Generate(request);
        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.All(result.Relaxation!.RunLengths.Values, run => Assert.Equal(RelaxationOptions.RelaxedConsecutiveDays, run));
        Assert.All(request.WorkingStaff, s => Assert.True(Longest(request, result, s.Id) <= RelaxationOptions.RelaxedConsecutiveDays));
    }

    [Fact]
    public void Engine_NeverRelaxesAStaffMembersOwnShorterLimit()
    {
        // 직원 3은 한도를 3일로 정했고 전월 말에 3일 연속 근무했다: 늘리지 않으므로 1일은 휴무이고, 나머지 3명이 1일에 일한다.
        var request = Scenario(allowed: true, carriedRun: 4, limits: [4, 4, 3, 4, 4, 4]);
        request.Carryover[3] = Carry(3, 3);
        var result = Generate(request);

        Assert.True(result.IsFeasible, result.ErrorMessage + string.Join(" | ", result.DiagnosticBottlenecks));
        Assert.DoesNotContain(3u, result.Relaxation!.RunLengths.Keys);
        Assert.True(Longest(request, result, 3) <= 3);
        Assert.True(ShiftCodes.IsOff(result.Assignments[3][1]));
    }

    [Fact]
    public void Engine_WhenEveryoneWithAnInfeasibleLimitIsShorter_StaysInfeasibleEvenWhenAllowed()
    {
        // 한도를 3일로 정한 직원 4명은 늘리지 않으므로 1일에 일할 사람이 없다.
        var request = Scenario(allowed: true, carriedRun: 3, limits: [4, 4, 3, 3, 3, 3]);
        var result = Generate(request);

        Assert.False(result.IsFeasible);
        Assert.Contains(result.DiagnosticBottlenecks, text => text.Contains("연속 근무 최대 3일"));
    }

    [Fact]
    public void Engine_Stopped_DoesNotRelax()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var result = new CpSatSchedulerEngine().GenerateSchedule(Scenario(allowed: true), onProgress: null, cancelled.Token);

        Assert.False(result.IsFeasible);
        Assert.Null(result.Relaxation);
    }

    // ---- 시도 순서 ----

    [Fact]
    public void Planner_PutsTheConsecutiveRelaxationInALaterSegment_SoItOnlyRunsAfterTheEarlierOnesAreProven()
    {
        var segments = RelaxationPlanner.Segments(RelaxationPlanner.Attempts(Scenario(allowed: true)));
        Assert.Equal(2, segments.Count);
        Assert.All(segments[0], stage => Assert.False(stage.RelaxRun));
        Assert.All(segments[1], stage => Assert.True(stage.RelaxRun));

        Assert.Single(RelaxationPlanner.Segments(RelaxationPlanner.Attempts(Scenario(allowed: false))));
    }

    [Fact]
    public void Planner_NotAllowed_NeverHasARunStage()
    {
        Assert.All(RelaxationPlanner.FeasibleStages(Scenario(allowed: false)), stage => Assert.False(stage.RelaxRun));
        Assert.False(RelaxationPlanner.Loosest(Scenario(allowed: false)).RelaxRun);
        Assert.True(RelaxationPlanner.Loosest(Scenario(allowed: true)).RelaxRun);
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

    // from~to일의 휴무 수. 0이면 그 기간을 쉬지 않고 근무한다.
    private static LinearExpr Offs(RosterModel built, uint id, int from, int to) =>
        LinearExpr.Sum(Enumerable.Range(from, to - from + 1).Select(d => built.X[(id, d, ShiftCodes.Off)]));

    [Fact]
    public void Model_RelaxedStage_AllowsUpToThirtyDaysForAFourDayStaffMember_ButNotForAShorterOne()
    {
        var request = Scenario(allowed: true, carriedRun: 0, limits: [4, 4, 4, 3, 4, 4]);
        request.Carryover.Clear();
        var strict = RosterModel.Build(request, diagnosticMode: false);
        var relaxed = RosterModel.Build(request, diagnosticMode: false, stage: new RelaxationStage(false, 0, RelaxRun: true));

        // 쉬지 않고 6일(3~8일)이나 12일(1~12일) 근무하는 것은 한도 4일에서는 불가능하고 늘린 한도에서는 가능하다.
        // 30일 한도 자체는 전월 말 이월 시험(Engine_NeverRaisesTheLimitPastThirty)이 본다.
        Assert.False(IsSolvable(strict, Offs(strict, 3, 3, 8) == 0));
        Assert.True(IsSolvable(relaxed, Offs(relaxed, 3, 3, 8) == 0));
        Assert.True(IsSolvable(relaxed, Offs(relaxed, 3, 1, 12) == 0));
        Assert.False(IsSolvable(relaxed, Offs(relaxed, 4, 3, 8) == 0)); // 한도를 3일로 정한 직원
    }

    [Fact]
    public void Model_RelaxedRun_ContinuingIntoTheNextMonthIsHeldToTheFourDayLimit()
    {
        var request = Scenario(allowed: true, carriedRun: 0);
        request.Carryover.Clear();
        var relaxed = RosterModel.Build(request, diagnosticMode: false, lookaheadDays: CpSatSolverSettings.LookaheadDays, stage: new RelaxationStage(false, 0, RelaxRun: true));

        // 7월 25~31일 7일 연속 근무는 허용하지만(늘린 한도) 8월 1일까지 이으면 월말에 이어진 연속 근무를 합쳐 4일을 넘는다.
        var week = Offs(relaxed, 3, 25, 31);
        Assert.True(IsSolvable(relaxed, week == 0, relaxed.X[(3, 32, ShiftCodes.Off)] == 1));
        Assert.False(IsSolvable(relaxed, week == 0, relaxed.X[(3, 32, ShiftCodes.Off)] == 0));
    }

    [Fact]
    public void RunCost_CountsTheDaysBeyondFourAndThePeople_LikeTheModel()
    {
        var request = Scenario(allowed: true, carriedRun: 0);
        request.Carryover[3] = Carry(3, 2);
        var days = new Dictionary<int, string>();
        for (int d = 1; d <= 31; d++)
        {
            days[d] = d <= 5 ? ShiftCodes.Day : ShiftCodes.Off;
        }

        var assignments = request.WorkingStaff.ToDictionary(s => s.Id, s => s.Id == 3 ? days : Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off));

        // 전월 2일 + 이번 달 1~5일: 연속 3~7일째 중 5·6·7일째(이번 달 3·4·5일)가 4일을 넘는다 → 3일, 1명. 한도가 4일인 직원은 6명.
        Assert.Equal(3 * (6 + 1) + 1, RosterModel.RunCostOf(request, assignments));
    }

    // ---- 공정성 단계는 4일 초과 연속 근무를 늘리지 못한다 ----

    // 6월(휴무가 남는 달) 한 팀 6명: 리더와 신규가 26~30일 희망 휴무라 월말 며칠은 나머지 4명이 모두 일해야 한다.
    private static ScheduleRequest MonthEndRuns(int workers)
    {
        var staff = Team();
        var request = new ScheduleRequest
        {
            Year = Year,
            Month = 6,
            StaffMembers = staff,
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            WantedRequests = [.. new uint[] { 1, 2 }.SelectMany(id => Enumerable.Range(26, 5).Select(d => new WantedOffEntity { StaffMemberId = id, Year = Year, Month = 6, Day = d }))],
            Options = new GenerationOptions
            {
                Workers = Math.Min(workers, Environment.ProcessorCount),
                FixedSeed = 3,
                FairnessBudget = 4.0,
                Relaxation = new RelaxationOptions { Allowed = true },
            },
        };
        return request;
    }

    [Fact]
    public void Engine_FairnessPhase_KeepsTheRefinedRunCost()
    {
        var request = MonthEndRuns(workers: 4);
        var result = Generate(request);
        Assert.True(result.IsFeasible, result.ErrorMessage);

        // 이 입력에서 4일을 넘는 연속 근무의 가장 작은 비용(다음 달 미리 보기 없이)을 따로 구한다. 공정성 단계가 끝난 근무표의 값이 그와 같아야 한다.
        var built = RosterModel.Build(request, diagnosticMode: false, lookaheadDays: 0, stage: new RelaxationStage(false, 0, RelaxRun: true));
        built.Model.Minimize(built.RunCost()!);
        var solver = new CpSolver { StringParameters = "num_workers:4 max_time_in_seconds:60 random_seed:1" };
        Assert.Equal(CpSolverStatus.Optimal, solver.Solve(built.Model));

        Assert.Equal((long)solver.ObjectiveValue, RosterModel.RunCostOf(request, result.Assignments));
        Assert.Empty(RunViolations(Validate(request, result, result.Relaxation)));
    }

    // ---- 시도 순서와 다음 달 확인 ----

    private static List<StaffMemberEntity> Teams(params int[] sizes)
    {
        var staff = new List<StaffMemberEntity>();
        uint id = 1;
        for (int team = 1; team <= sizes.Length; team++)
        {
            for (int k = 0; k < sizes[team - 1]; k++, id++)
            {
                var role = k == 0 ? NurseRole.Leader : k == 1 ? NurseRole.Newbie : NurseRole.General;
                staff.Add(new StaffMemberEntity { Id = id, Name = $"{team}팀-{k}", Role = role, TeamId = team, MaxConsecutiveDays = 4, TenureMonths = 24 });
            }
        }

        return staff;
    }

    private static ScheduleRequest ShortMonth(List<StaffMemberEntity> staff, int month = 5) => new()
    {
        Year = Year,
        Month = month,
        StaffMembers = staff,
        LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
        Options = new GenerationOptions { Workers = 1, FixedSeed = 5, FairnessBudget = 0.05, Relaxation = new RelaxationOptions { Allowed = true, OffDayLimit = 2 } },
    };

    [Theory]
    [InlineData(RelaxationKind.OffDayDeviation)]
    [InlineData(RelaxationKind.MidRemoval)]
    public void Attempts_WithTwoTeamsOfFiveAndFour_PutEveryRunAttemptAfterEveryOtherOne_KeepingTheirOrder(RelaxationKind first)
    {
        var request = ShortMonth(Teams(5, 4));
        request.Options.Relaxation.First = first;
        var attempts = RelaxationPlanner.Attempts(request).ToList();

        int firstRun = attempts.FindIndex(a => a.RelaxRun);
        Assert.True(firstRun > 0);
        Assert.All(attempts.Skip(firstRun), a => Assert.True(a.RelaxRun));
        Assert.All(attempts.Take(firstRun), a => Assert.False(a.RelaxRun));

        // 연속 근무일 늘리기를 더한 시도는 그것을 뺀 시도와 같은 순서이고, 둘 다 한 가지 이상 휴무 기준 완화를 쓴다(휴무가 모자란 달이다).
        Assert.Equal(attempts.Take(firstRun), attempts.Skip(firstRun).Select(a => a with { RelaxRun = false }));
        Assert.All(attempts, a => Assert.True(a.RemoveMid || a.OffDayDeviation > 0));
        Assert.Equal(2, RelaxationPlanner.Segments(attempts).Count);
    }

    [Fact]
    public void Engine_AnEarlierAttemptThatFailsTheNextMonthCheck_YieldsToALaterOneThatPasses()
    {
        // 5월(휴무가 모자란 달)에 첫 시도(휴무 줄이기)는 6월 1~5일 희망 휴무까지 이어 가면 불가능하지만 이어 가기 없이는 풀린다. 뒤 시도가 이어 가면 그 근무표를 써야 한다.
        var request = ShortMonth(Teams(5));
        request.Options.Relaxation.OffDayLimit = 1;
        request.WantedRequests =
        [
            new() { StaffMemberId = 4, Year = Year, Month = 5, Day = 26 }, new() { StaffMemberId = 1, Year = Year, Month = 6, Day = 1 },
            new() { StaffMemberId = 5, Year = Year, Month = 6, Day = 2 }, new() { StaffMemberId = 2, Year = Year, Month = 6, Day = 2 },
            new() { StaffMemberId = 3, Year = Year, Month = 5, Day = 29 }, new() { StaffMemberId = 1, Year = Year, Month = 5, Day = 27 },
            new() { StaffMemberId = 2, Year = Year, Month = 5, Day = 28 }, new() { StaffMemberId = 2, Year = Year, Month = 6, Day = 5 },
        ];

        var first = RelaxationPlanner.Attempts(request).First();
        Assert.False(SolvableWith(request, first, CpSatSolverSettings.LookaheadDays));
        Assert.True(SolvableWith(request, first, 0));

        var result = Generate(request);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.False(result.NextMonthNotGuaranteed);
        // 첫 시도는 두 사람이 1일씩 줄이는 것이다. 쓴 것은 M을 없앴거나 한 사람이 2일을 줄인 뒤 시도다.
        Assert.True(result.Relaxation!.MidRemoved || result.Relaxation.OffDayReductions.Values.Any(days => days == 2));
    }

    private static bool SolvableWith(ScheduleRequest request, RelaxationStage stage, int lookahead)
    {
        var built = RosterModel.Build(request, diagnosticMode: false, lookaheadDays: lookahead, stage: stage);
        var status = new CpSolver { StringParameters = "num_workers:1 max_time_in_seconds:20 random_seed:1" }.Solve(built.Model);
        return status is CpSolverStatus.Feasible or CpSolverStatus.Optimal;
    }

    // ---- 진단: 합집합 모델과 단계별 탐색 ----

    [Fact]
    public void Diagnosis_UnionModelInAShortMonth_AlsoRelaxesTheRunLimit()
    {
        var request = ShortMonth(Teams(5));
        var loosest = RelaxationPlanner.Loosest(request);
        Assert.True(loosest is { Union: true, RelaxRun: true });

        var built = RosterModel.Build(request, diagnosticMode: true, lookaheadDays: 0, stage: loosest);
        Assert.Contains(built.Groups.Values, text => text.Contains("연속 근무 최대 30일"));

        request.Options.Relaxation.Allowed = false;
        var plain = RosterModel.Build(request, diagnosticMode: true, lookaheadDays: 0, stage: RelaxationPlanner.Loosest(request));
        Assert.DoesNotContain(plain.Groups.Values, text => text.Contains("연속 근무 최대 30일"));
    }

    [Fact]
    public void FindConflicts_WhenTheUnionSearchGivesUp_ReallyUsesThePerStageSearch()
    {
        var request = ShortMonth(Teams(5));
        request.WantedRequests = [.. Enumerable.Range(1, 14).Select(d => new WantedOffEntity { StaffMemberId = 3, Year = Year, Month = 5, Day = d })];

        // 합집합 탐색의 계산량을 거의 없애면 좁히지 못하고, 단계별 탐색이 이름을 붙인 결과를 돌려준다.
        var lines = CpSatSchedulerEngine.FindConflicts(request, CancellationToken.None, budget: 0.0001);

        Assert.Contains(lines, text => text.Contains("완화마다 따로 찾았습니다"));
        Assert.Contains(lines, text => text.StartsWith("[휴무 줄이기") && text.Contains("다음 조건을 모두 함께 지킬 수는 없습니다"));
        Assert.Contains(lines, text => text.Contains("희망 휴무"));
    }

    // ---- 월말 이월 ----

    [Fact]
    public void Carryover_AfterARelaxedRun_CarriesTheActualLength_AndTheNextMonthStartsWithOffs()
    {
        var request = Scenario(allowed: true);

        // 한 사람이 월말까지 7일을 이어서 근무한 근무표(손으로 만듦)의 이월은 실제 일수다.
        var days = Enumerable.Range(1, 31).ToDictionary(d => d, d => d >= 25 ? ShiftCodes.Day : ShiftCodes.Off);
        var carry = CarryoverCalculator.Calculate(3, days, 31);
        Assert.Equal(7, carry.ConsecutiveWorkDaysAtMonthEnd);

        // 다음 달(8월)은 그 사람이 1일 휴무여야 한다(7일 + 1일 > 4일). 늘린 한도를 쓰지 않는 평범한 만들기다.
        var next = new ScheduleRequest
        {
            Year = Year,
            Month = 8,
            StaffMembers = Team(),
            LeaderNightDelegates = [3, 4, 5, 6, 2],
            Carryover = new Dictionary<uint, PreviousMonthCarryover> { [3] = carry },
            Options = request.Options,
        };
        next.Options.Relaxation = new RelaxationOptions();
        var august = Generate(next);
        Assert.True(august.IsFeasible, august.ErrorMessage);
        Assert.True(ShiftCodes.IsOff(august.Assignments[3][1]));
    }

    // ---- 규칙 검사기 ----

    private static (ScheduleRequest Request, ScheduleResult Result) HandMade(int run, int[]? limits = null)
    {
        var request = Scenario(allowed: false, limits: limits);
        request.Carryover.Clear();
        request.WantedRequests = [];
        var assignments = request.WorkingStaff.ToDictionary(s => s.Id, _ => Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Off));
        int start = run > 20 ? 1 : 10;
        for (int d = start; d < start + run; d++)
        {
            assignments[3][d] = ShiftCodes.Day;
        }

        return (request, new ScheduleResult { Year = Year, Month = July, Assignments = assignments });
    }

    [Fact]
    public void Validator_AllowsARecordedRunUpToThatLength_AndNoMore()
    {
        var (request, result) = HandMade(run: 6);
        Assert.Equal(2, RunViolations(Validate(request, result, relaxation: null)).Count); // 5일째와 6일째

        var recorded = new RosterRelaxation(false, new Dictionary<uint, int>(), 3, new Dictionary<uint, int> { [3] = 6 });
        Assert.Empty(RunViolations(Validate(request, result, recorded)));

        var tooShort = new RosterRelaxation(false, new Dictionary<uint, int>(), 3, new Dictionary<uint, int> { [3] = 5 });
        Assert.Single(RunViolations(Validate(request, result, tooShort)));

        var otherPerson = new RosterRelaxation(false, new Dictionary<uint, int>(), 3, new Dictionary<uint, int> { [4] = 6 });
        Assert.Equal(2, RunViolations(Validate(request, result, otherPerson)).Count);
    }

    [Fact]
    public void Validator_NeverAllowsMoreThanThirty_NorAnythingForAShorterOwnLimit_NorTheOldRules()
    {
        var (request, result) = HandMade(run: 31);
        var huge = new RosterRelaxation(false, new Dictionary<uint, int>(), 3, new Dictionary<uint, int> { [3] = 99 });
        Assert.Single(RunViolations(Validate(request, result, huge))); // 31일째만 위반

        var (shortRequest, shortResult) = HandMade(run: 5, limits: [4, 4, 3, 4, 4, 4]);
        var recorded = new RosterRelaxation(false, new Dictionary<uint, int>(), 3, new Dictionary<uint, int> { [3] = 5 });
        Assert.NotEmpty(RunViolations(Validate(shortRequest, shortResult, recorded)));

        var (oldRequest, oldResult) = HandMade(run: 6);
        var sixRecord = new RosterRelaxation(false, new Dictionary<uint, int>(), 3, new Dictionary<uint, int> { [3] = 6 });
        Assert.NotEmpty(RunViolations(Validate(oldRequest, oldResult, sixRecord, RosterRuleSet.Legacy))); // 2.0.0 규칙에는 완화가 없다
    }

    [Fact]
    public void RosterRelaxation_RoundTripsTheRunRecord_AndSkipsWhatItDoesNotKnow()
    {
        var relaxation = new RosterRelaxation(true, new Dictionary<uint, int> { [2] = 1 }, 3, new Dictionary<uint, int> { [9] = 8, [4] = 5 });
        Assert.Equal("m;off=2:1;run=4:5,9:8", relaxation.Encode());

        var parsed = RosterRelaxation.Parse("later=1;run=4:5,x:2,9:8,3:0;m;off=2:1");
        Assert.Equal(new Dictionary<uint, int> { [4] = 5, [9] = 8 }, parsed.RunLengths.ToDictionary());
        Assert.True(parsed.MidRemoved);
        Assert.False(RosterRelaxation.Parse("run=4:5").IsNone);
        Assert.True(RosterRelaxation.Parse("later=1").IsNone);
    }

    // ---- 사전 점검 ----

    [Fact]
    public void PreValidate_WithTheOptionOn_NeverBlocksARelaxableInput()
    {
        // 1일에 일할 사람이 모자란 입력은 연속 근무일 늘리기로만 풀린다. 사전 점검은 허락 여부와 상관없이 막지 않는다(필요조건만 본다).
        Assert.True(InfeasibilityDiagnostics.PreValidate(Scenario(allowed: true)).IsValid);
        Assert.True(InfeasibilityDiagnostics.PreValidate(Scenario(allowed: false)).IsValid);
    }

    [Fact]
    public void ConsecutiveLimit_RelaxesOnlyAFourDayLimit()
    {
        var staff = Team([4, 4, 3, 2, 1, 4]);
        Assert.Equal([30, 30, 3, 2, 1, 30], staff.Select(s => RelaxationOptions.ConsecutiveLimit(s, relaxed: true)));
        Assert.Equal([4, 4, 3, 2, 1, 4], staff.Select(s => RelaxationOptions.ConsecutiveLimit(s, relaxed: false)));
    }

    // ---- 불러온 근무표의 추정 ----

    private static RosterRelaxation Infer(ScheduleRequest request, ScheduleResult result) =>
        RelaxationPlanner.Infer(request.Year, request.Month, request.WorkingStaff, result.Assignments, request.Teams, request.Carryover);

    [Fact]
    public void Infer_ReadsALongRunBack_InAMonthThatIsNotShort()
    {
        var (request, result) = HandMade(run: 6);
        var inferred = Infer(request, result);

        Assert.Equal(new Dictionary<uint, int> { [3] = 6 }, inferred.RunLengths.ToDictionary());
        Assert.Empty(RunViolations(Validate(request, result, inferred)));
        Assert.False(inferred.MidRemoved);
        Assert.Empty(inferred.OffDayReductions); // 휴무 합계가 모자라지 않은 달은 휴무 완화를 추정하지 않는다
    }

    [Fact]
    public void Infer_KeepsAWarning_ForARunPastThirty_ForAShorterOwnLimit_AndWithoutLongRuns()
    {
        var (request, tooLong) = HandMade(run: 31);
        Assert.True(Infer(request, tooLong).IsNone);
        Assert.NotEmpty(RunViolations(Validate(request, tooLong, Infer(request, tooLong))));

        var (shortRequest, shortRun) = HandMade(run: 5, limits: [4, 4, 3, 4, 4, 4]);
        Assert.True(Infer(shortRequest, shortRun).IsNone);

        var (plainRequest, plain) = HandMade(run: 4);
        Assert.True(Infer(plainRequest, plain).IsNone);
    }

    [Fact]
    public void Infer_CountsTheCarriedDaysInTheFirstRun()
    {
        var (request, result) = HandMade(run: 0);
        for (int d = 1; d <= 3; d++)
        {
            result.Assignments[3][d] = ShiftCodes.Day;
        }

        request.Carryover[3] = Carry(3, 3);
        Assert.Equal(6, Infer(request, result).RunLengths[3]);
    }

    // ---- #42 검토의 남은 항목 ----

    [Fact]
    public void FindConflicts_FallsBackToTheStageThatAloneIsInfeasible_WhenTheUnionSearchGivesUp()
    {
        // 희망 휴무가 휴무 상한(13일)보다 많다. 합집합 탐색이 포기했을 때 쓰는 단계별 탐색은 단계마다 이름을 붙여 부딪히는 조건을 알린다.
        var staff = new List<StaffMemberEntity>();
        for (uint id = 1; id <= 5; id++)
        {
            staff.Add(new StaffMemberEntity { Id = id, Name = $"직원{id}", Role = id == 1 ? NurseRole.Leader : id == 2 ? NurseRole.Newbie : NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4, TenureMonths = 24 });
        }

        var request = new ScheduleRequest
        {
            Year = Year,
            Month = 5,
            StaffMembers = staff,
            LeaderNightDelegates = [2, 3, 4, 5],
            WantedRequests = [.. Enumerable.Range(1, 14).Select(d => new WantedOffEntity { StaffMemberId = 3, Year = Year, Month = 5, Day = d })],
            Options = new GenerationOptions { Workers = 1, FixedSeed = 5, Relaxation = new RelaxationOptions { Allowed = true } },
        };

        var lines = CpSatSchedulerEngine.FindConflictsPerStage(request, CancellationToken.None);

        Assert.NotNull(lines);
        Assert.Contains(lines, text => text.StartsWith("[휴무 줄이기") && text.Contains("다음 조건을 모두 함께 지킬 수는 없습니다"));
        Assert.Contains(lines, text => text.Contains("직원3") && text.Contains("희망 휴무"));
        Assert.Contains(lines, text => text.StartsWith("[M 없애기") || text.StartsWith("[휴무 줄이기") && text.Contains("M 없애기"));
    }

    [Fact]
    public void UnionModel_LabelDoesNotSayAtLeastTheBasisWhenTheLowerBoundIsBelowIt()
    {
        var staff = new List<StaffMemberEntity>();
        for (uint id = 1; id <= 5; id++)
        {
            staff.Add(new StaffMemberEntity { Id = id, Name = $"직원{id}", Role = id == 1 ? NurseRole.Leader : NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4, TenureMonths = 24 });
        }

        var request = new ScheduleRequest
        {
            Year = Year, Month = 5, StaffMembers = staff, LeaderNightDelegates = [2, 3, 4, 5],
            Options = new GenerationOptions { Relaxation = new RelaxationOptions { Allowed = true } },
        };
        var built = RosterModel.Build(request, diagnosticMode: true, lookaheadDays: 0, stage: RelaxationPlanner.Loosest(request));

        var label = Assert.Single(built.Groups.Values, text => text.StartsWith("'직원3'의 이번 달 휴무"));
        Assert.DoesNotContain("이상", label);
        Assert.Contains("줄일 수 있는 한도 안", label);
    }

    [Fact]
    public void UnionModel_MidStaysOptionalOnMondaysAndFridays_OnlyInAShortMonth()
    {
        var staff = new List<StaffMemberEntity>();
        for (uint id = 1; id <= 5; id++)
        {
            staff.Add(new StaffMemberEntity { Id = id, Name = $"직원{id}", Role = id == 1 ? NurseRole.Leader : NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4, TenureMonths = 24 });
        }

        ScheduleRequest Request(int month, bool allowed) => new()
        {
            Year = Year, Month = month, StaffMembers = staff, LeaderNightDelegates = [2, 3, 4, 5],
            Options = new GenerationOptions { Relaxation = new RelaxationOptions { Allowed = allowed } },
        };

        // 5월(휴무 합계가 모자람) 1일은 금요일: 합집합 모델은 M이 없어도 된다. 하나도 없는 날을 허용하는지 직접 본다.
        var may = Request(5, allowed: true);
        var union = RosterModel.Build(may, diagnosticMode: true, lookaheadDays: 0, stage: RelaxationPlanner.Loosest(may));
        Assert.True(IsSolvable(union, LinearExpr.Sum(staff.Select(s => union.X[(s.Id, 1, ShiftCodes.Mid)])) == 0));

        // 휴무가 모자라지 않은 달(6명)에서는 완화가 없으므로 M 요구를 풀지 않는다.
        var six = Scenario(allowed: true);
        var loosest = RelaxationPlanner.Loosest(six);
        Assert.False(loosest.Union);
        Assert.False(loosest.RemoveMid);
        var plain = RosterModel.Build(six, diagnosticMode: true, lookaheadDays: 0, stage: loosest);
        Assert.False(IsSolvable(plain, LinearExpr.Sum(six.WorkingStaff.Select(s => plain.X[(s.Id, 3, ShiftCodes.Mid)])) == 0)); // 7월 3일은 금요일
    }

    [Fact]
    public void Preview_SaysThatALaterAttemptThatKeepsTheNextMonthCanWin()
    {
        var staff = new List<StaffMemberEntity>();
        for (uint id = 1; id <= 5; id++)
        {
            staff.Add(new StaffMemberEntity { Id = id, Name = $"직원{id}", Role = id == 1 ? NurseRole.Leader : NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4, TenureMonths = 24 });
        }

        var request = new ScheduleRequest
        {
            Year = Year, Month = 5, StaffMembers = staff, LeaderNightDelegates = [2, 3, 4, 5],
            Options = new GenerationOptions { Relaxation = new RelaxationOptions { Allowed = true } },
        };
        var text = RelaxationTexts.Preview(request);
        Assert.Contains("앞의 것이 이어 가지 못하면 뒤의 것을 쓸 수 있습니다", text);
        Assert.DoesNotContain("앞의 것으로 되면 뒤의 것은 쓰지 않습니다", text);
        Assert.Contains("연속 근무 한도 늘리기", text);
        Assert.Contains("30일", RelaxationTexts.RunPreview(request));
        Assert.Equal(string.Empty, RelaxationTexts.RunPreview(Scenario(allowed: false)));
    }

    // ---- 알림 문장 ----

    [Fact]
    public void Texts_NameWhoWorksHowManyConsecutiveDays_InTheSaveNoteAndTheStatus()
    {
        var relaxation = new RosterRelaxation(false, new Dictionary<uint, int>(), 3, new Dictionary<uint, int> { [3] = 6, [4] = 5 });
        string NameOf(uint id) => $"직원{id}";

        var note = RelaxationTexts.SaveNote(Year, July, relaxation, NameOf);
        Assert.Equal("연속 근무 한도(4일)를 늘렸습니다: '직원3' 6일 연속 근무, '직원4' 5일 연속 근무", note);
        Assert.Equal("'직원3' 6일 연속 근무, '직원4' 5일 연속 근무", RelaxationTexts.Summary(July, relaxation, NameOf));

        var both = new RosterRelaxation(true, new Dictionary<uint, int> { [2] = 1 }, 3, new Dictionary<uint, int> { [3] = 6 });
        var combined = RelaxationTexts.SaveNote(Year, July, both, NameOf);
        Assert.Contains("휴무 기준(토·일 8일 + 1일 = 9일)을 완화했습니다", combined);
        Assert.Contains("연속 근무 한도(4일)를 늘렸습니다: '직원3' 6일 연속 근무", combined);
        Assert.Contains("연속 근무 한도", RelaxationTexts.ImportNote(Year, July, relaxation, NameOf));
    }
}

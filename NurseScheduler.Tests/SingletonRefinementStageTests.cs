using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 휴무 기준 완화 단계에서의 공정성 목적과 마지막 다듬기, 다듬기가 근무표를 바꾸는 순서, 화면에 마지막으로 보인 근무표.
/// 한 팀 5명의 2026년 5월은 휴무 합계가 기준(11일 × 5명)에 2일 모자라 완화 단계로만 근무표를 만들 수 있다.
/// </summary>
public class SingletonRefinementStageTests
{
    private static ScheduleRequest ShortMay(RelaxationKind first, FairnessEffort effort = FairnessEffort.Thorough, int seed = 5)
    {
        var staff = Enumerable.Range(1, 5).Select(i => new StaffMemberEntity
        {
            Id = (uint)i,
            Name = $"직원{i}",
            Role = i == 1 ? NurseRole.Leader : i == 2 ? NurseRole.Newbie : NurseRole.General,
            TeamId = 1,
            MaxConsecutiveDays = 4,
            TenureMonths = 24,
        }).ToList();
        return new ScheduleRequest
        {
            Year = 2026,
            Month = 5,
            StaffMembers = staff,
            LeaderNightDelegates = [2, 3, 4, 5],
            Options = new GenerationOptions
            {
                Workers = Math.Min(4, Environment.ProcessorCount),
                FixedSeed = seed,
                FairnessEffort = effort,
                FairnessBudget = 30,
                Relaxation = new RelaxationOptions { Allowed = true, First = first, OffDayLimit = 1 },
            },
        };
    }

    /// <summary>엔진이 먼저 시도하는 단계(M 없애기 또는 휴무 1일 줄이기).</summary>
    private static RelaxationStage FirstStage(ScheduleRequest request) => RelaxationPlanner.Attempts(request).First();

    private static List<ValidationWarning> HardViolations(ScheduleRequest request, Dictionary<uint, Dictionary<int, string>> roster, RosterRelaxation? relaxation) =>
        RosterValidator.ValidateRoster(
            request.Year, request.Month, request.WorkingStaff, roster, RosterRuleSet.Current, request.WantedRequests,
            request.LeaderNightDelegates, request.Carryover, request.Teams, relaxation: relaxation ?? RosterRelaxation.None)
        .Where(w => w.IsHardViolation).ToList();

    private static int MidCount(Dictionary<uint, Dictionary<int, string>> roster) =>
        roster.Values.Sum(days => days.Values.Count(code => code == ShiftCodes.Mid));

    [Fact]
    public void ShortMay_FirstStageFollowsTheFirstRelaxationSetting()
    {
        Assert.Equal(new RelaxationStage(RemoveMid: true, OffDayDeviation: 0), FirstStage(ShortMay(RelaxationKind.MidRemoval)));
        var deviation = FirstStage(ShortMay(RelaxationKind.OffDayDeviation));
        Assert.False(deviation.RemoveMid);
        Assert.Equal(1, deviation.OffDayDeviation);
        Assert.Equal(2, deviation.MaxReducedPeople);
    }

    [Theory]
    [InlineData(RelaxationKind.MidRemoval)]
    [InlineData(RelaxationKind.OffDayDeviation)]
    public void FairnessAndRefinementModels_MeasureTheWorkDeviationFromTheStagesAverage(RelaxationKind first)
    {
        // M을 없앤 달은 필요한 근무가 M만큼 적으므로 총 근무일 편차의 평균도 그만큼 낮다. 공정성 모델과 다듬기 모델이 같은 평균을 쓴다.
        var request = ShortMay(first);
        var stage = FirstStage(request);
        int expected = RosterMath.TotalWorkingShifts(2026, 5, 1, stage.RemoveMid) / 5;
        Assert.Equal(stage.RemoveMid ? 18 : 20, expected);

        var fairness = CpSatSchedulerEngine.BuildPhaseModels(request, 0, stage).Fairness.Model.Model;
        var refinement = CpSatSchedulerEngine.BuildRefinementModel(request, 0, stage, fairnessLimit: 1_000_000, spreadLimit: 31).Model.Model;
        foreach (var proto in new[] { fairness, refinement })
        {
            foreach (var s in request.WorkingStaff)
            {
                int dev = proto.Variables.Select((v, i) => (v.Name, i)).Single(v => v.Name == $"work_dev_{s.Id}").i;
                int count = proto.Variables.Select((v, i) => (v.Name, i)).Single(v => v.Name == $"work_count_{s.Id}").i;
                var links = proto.Constraints
                    .Where(c => c.Linear is { } l && l.Vars.Count == 2 && l.Vars.Contains(dev) && l.Vars.Contains(count))
                    .ToList();
                Assert.Equal(2, links.Count);
                var bounds = links.SelectMany(c => c.Linear.Domain).Where(b => b is not long.MinValue and not long.MaxValue).Select(b => Math.Abs(b)).ToList();
                Assert.Equal(new long[] { expected, expected }, bounds);
            }
        }
    }

    [Theory]
    [InlineData(RelaxationKind.MidRemoval)]
    [InlineData(RelaxationKind.OffDayDeviation)]
    public void FairnessObjectiveValue_IsTheSolversOptimum_InARelaxedStage(RelaxationKind first)
    {
        var request = ShortMay(first);
        var stage = FirstStage(request);
        var fairness = CpSatSchedulerEngine.BuildPhaseModels(request, 0, stage).Fairness;
        var solver = new CpSolver { StringParameters = "random_seed:1 num_workers:1 max_deterministic_time:60" };
        Assert.Equal(CpSolverStatus.Optimal, solver.Solve(fairness.Model));

        var roster = fairness.ExtractAssignments(v => solver.BooleanValue(v));
        Assert.Equal((long)solver.ObjectiveValue, CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, roster));
        if (stage.RemoveMid)
        {
            // 완화 없는 평균으로 재면 값이 다르다(M을 없앤 달의 근무일은 평균 20일에 못 미친다).
            Assert.NotEqual(CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, roster), CpSatSchedulerEngine.FairnessObjectiveValue(request, RelaxationStage.None, roster));
        }
    }

    [Theory]
    [InlineData(RelaxationKind.MidRemoval)]
    [InlineData(RelaxationKind.OffDayDeviation)]
    public void RefineSingletonNights_InARelaxedStage_KeepsTheStagesRulesAndRemovesSingletons(RelaxationKind first)
    {
        // 휴무 합계가 모자란 달은 완화 없는 규칙으로는 근무표가 없으므로, 다듬기가 같은 단계로 풀지 않으면 아무것도 바꾸지 못한다.
        var request = ShortMay(first);
        var stage = FirstStage(request);
        var fairness = CpSatSchedulerEngine.BuildPhaseModels(request, 0, stage).Fairness;
        fairness.Model.Add(fairness.X[(3, 1, ShiftCodes.Night)] == 0);
        fairness.Model.Add(fairness.X[(3, 2, ShiftCodes.Night)] == 1);
        fairness.Model.Add(fairness.X[(3, 3, ShiftCodes.Night)] == 0);
        var solver = new CpSolver { StringParameters = "random_seed:1 num_workers:1 max_deterministic_time:5" };
        Assert.Contains(solver.Solve(fairness.Model), new[] { CpSolverStatus.Optimal, CpSolverStatus.Feasible });
        var chosen = fairness.ExtractAssignments(v => solver.BooleanValue(v));
        var hint = fairness.Snapshot(v => solver.BooleanValue(v));
        Assert.Empty(HardViolations(request, chosen, RelaxationPlanner.Used(request, stage, chosen)));

        // 같은 완화 단계의 근무표는 마지막 다듬기 모델에도 들어간다. 전체 칸을 고정해 단계가 빠지면 불가능해지도록 확인한다.
        var fixedModel = CpSatSchedulerEngine.BuildRefinementModel(request, 0, stage,
            CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, chosen), CpSatSchedulerEngine.MaxFairnessSpread(request, chosen));
        foreach (var (id, days) in chosen)
            foreach (var (day, code) in days)
                fixedModel.Model.Add(fixedModel.X[(id, day, code == ShiftCodes.WantedOff ? ShiftCodes.Off : code)] == 1);
        var fixedSolver = new CpSolver { StringParameters = "num_workers:1 stop_after_first_solution:true" };
        Assert.Contains(fixedSolver.Solve(fixedModel.Model), new[] { CpSolverStatus.Optimal, CpSolverStatus.Feasible });

        var reports = new List<long>();
        var refined = CpSatSchedulerEngine.RefineSingletonNights(request, 0, stage, chosen, hint, "random_seed:1 num_workers:1 max_deterministic_time:5", (_, f) => reports.Add(f), CancellationToken.None);

        // 풀이는 최적 증명이 없을 수 있으므로 후보가 있으면 반드시 개선인지 확인하고, 없으면 고른 근무표를 유지한다.
        Assert.True(CpSatSchedulerEngine.CountSingletonNights(request, refined) <= CpSatSchedulerEngine.CountSingletonNights(request, chosen));
        if (reports.Count == 0) Assert.Same(chosen, refined);
        Assert.True(CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, refined) <= CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, chosen));
        Assert.True(CpSatSchedulerEngine.MaxFairnessSpread(request, refined) <= CpSatSchedulerEngine.MaxFairnessSpread(request, chosen));

        // 다듬은 근무표가 쓴 완화는 그 단계 안이고, 그 기록으로 규칙 검사기를 통과한다.
        var used = RelaxationPlanner.Used(request, stage, refined);
        Assert.NotNull(used);
        Assert.Equal(stage.RemoveMid, used.MidRemoved);
        if (stage.RemoveMid)
        {
            Assert.Equal(0, MidCount(refined));
            Assert.Empty(used.OffDayReductions);
        }
        else
        {
            Assert.InRange(used.OffDayReductions.Count, 1, stage.MaxReducedPeople!.Value);
            Assert.All(used.OffDayReductions.Values, days => Assert.Equal(1, days));
        }

        Assert.Empty(HardViolations(request, refined, used));
    }

    [Theory]
    [InlineData(RelaxationKind.MidRemoval)]
    [InlineData(RelaxationKind.OffDayDeviation)]
    public void GenerateSchedule_RelaxedMonth_RefinesAfterFairnessAndRecordsTheFinalRoster(RelaxationKind first)
    {
        var request = ShortMay(first);
        var stage = FirstStage(request);
        var progress = new List<ScheduleProgress>();

        var result = new CpSatSchedulerEngine().GenerateSchedule(request, progress.Add, CancellationToken.None);

        Assert.True(result.IsFeasible, result.ErrorMessage + string.Join(" | ", result.DiagnosticBottlenecks));
        Assert.DoesNotContain(result.Warnings, w => w.IsHardViolation);

        // 완화 기록은 다듬은 뒤의 근무표에서 센다.
        var used = RelaxationPlanner.Used(request, stage, result.Assignments);
        Assert.NotNull(result.Relaxation);
        Assert.Equal(used!.MidRemoved, result.Relaxation.MidRemoved);
        Assert.Equal(used.OffDayReductions.OrderBy(p => p.Key), result.Relaxation.OffDayReductions.OrderBy(p => p.Key));
        Assert.Equal(stage.RemoveMid, result.Relaxation.MidRemoved);

        // 화면에 마지막으로 보인 근무표가 돌려주는 근무표이고, 번호는 이어지고 목적값은 줄기만 한다.
        Assert.Equal(Enumerable.Range(1, progress.Count), progress.Select(p => p.SolutionCount));
        Assert.All(progress.Zip(progress.Skip(1)), pair => Assert.True(pair.Second.Objective <= pair.First.Objective));
        Assert.True(CpSatSchedulerEngine.SameRoster(progress[^1].Assignments, result.Assignments));

        // 공정성 단계가 최적을 증명한 경우에만 같은 단계의 최적값과 견준다. 마지막 다듬기의 최적 여부는 여기서 알 수 없다.
        if (result.IsOptimal)
        {
            var fairness = CpSatSchedulerEngine.BuildPhaseModels(request, CpSatSolverSettings.LookaheadDays, stage).Fairness;
            var solver = new CpSolver { StringParameters = "random_seed:1 num_workers:1 max_deterministic_time:60" };
            Assert.Equal(CpSolverStatus.Optimal, solver.Solve(fairness.Model));
            Assert.Equal((long)solver.ObjectiveValue, CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, result.Assignments));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void GenerateSchedule_NormalEffort_LastProgressIsTheReturnedRoster(int seed)
    {
        // 보통 단계는 고른 근무표를 잡으면 멈추지만, 다른 작업이 최적을 증명하면 알리지 않은 근무표를 돌려줄 수 있다. 그때도 마지막으로 알린 근무표가 돌려주는 근무표다.
        var request = ShortMay(RelaxationKind.MidRemoval, FairnessEffort.Normal, seed);
        var progress = new List<ScheduleProgress>();

        var result = new CpSatSchedulerEngine().GenerateSchedule(request, progress.Add, CancellationToken.None);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Equal(Enumerable.Range(1, progress.Count), progress.Select(p => p.SolutionCount));
        Assert.True(CpSatSchedulerEngine.SameRoster(progress[^1].Assignments, result.Assignments));
    }

    private static Dictionary<int, string> Days(string pattern) =>
        Enumerable.Range(1, 31).ToDictionary(d => d, d => (d <= pattern.Length ? pattern[d - 1] : 'O') switch
        {
            'N' => ShiftCodes.Night,
            'D' => ShiftCodes.Day,
            'E' => ShiftCodes.Evening,
            _ => ShiftCodes.Off,
        });

    private static Dictionary<uint, Dictionary<int, string>> Roster(string first, string second) =>
        new() { [1] = Days(first), [2] = Days(second) };

    /// <summary>같은 팀 일반 둘(둘 다 추가 밤 근무자, 근속 같음)의 2026년 5월. 다듬기가 근무표를 바꾸는 순서만 보므로 근무표는 규칙을 지키지 않아도 된다.</summary>
    private static ScheduleRequest TwoDelegates() => new()
    {
        Year = 2026,
        Month = 5,
        StaffMembers =
        [
            new StaffMemberEntity { Id = 1, Name = "A", TeamId = 1, Role = NurseRole.General, TenureMonths = 12 },
            new StaffMemberEntity { Id = 2, Name = "B", TeamId = 1, Role = NurseRole.General, TenureMonths = 12 },
        ],
        LeaderNightDelegates = [1, 2],
    };

    [Fact]
    public void SingletonRefinement_ReportsOnlyFewerSingletonsWithFairnessThatNeverRises_AndNothingAfterStopping()
    {
        var request = TwoDelegates();
        var stage = RelaxationStage.None;
        long Fairness(Dictionary<uint, Dictionary<int, string>> roster) => CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, roster);
        int Singletons(Dictionary<uint, Dictionary<int, string>> roster) => CpSatSchedulerEngine.CountSingletonNights(request, roster);

        var chosen = Roster("ONOONOONO", "");
        var better = Roster("ONOONO", "OOOOOOONN");      // 하루짜리 2개, 공정성이 훨씬 좋다.
        var worseThanBetter = Roster("ON", "");          // 하루짜리 1개, 고른 근무표보다는 공정하지만 앞서 바꾼 근무표보다 덜 공정하다.
        var best = Roster("ONOONN", "OOOOOOONNN");       // 하루짜리 1개, 앞서 바꾼 근무표보다도 공정하다.
        var none = Roster("OOOONNN", "OOOOOOONNN");      // 하루짜리 없음, 가장 공정하다.
        Assert.Equal([3, 2, 1, 1, 0], new[] { chosen, better, worseThanBetter, best, none }.Select(Singletons));
        Assert.True(Fairness(better) < Fairness(worseThanBetter) && Fairness(worseThanBetter) < Fairness(chosen));
        Assert.True(Fairness(best) <= Fairness(better));
        Assert.True(Fairness(none) <= Fairness(best));

        using var cts = new CancellationTokenSource();
        var reports = new List<(Dictionary<uint, Dictionary<int, string>> Roster, long Fairness)>();
        var refinement = new SingletonRefinement(request, stage, chosen, (r, f) => reports.Add((r, f)), cts.Token);
        Assert.Equal(Fairness(chosen), refinement.FairnessLimit);
        Assert.Equal(3, refinement.SpreadLimit);
        Assert.Same(chosen, refinement.Best);

        Assert.True(refinement.Offer(better));
        Assert.False(refinement.Offer(worseThanBetter));
        Assert.True(refinement.Offer(best));
        Assert.Same(best, refinement.Best);

        // 멈춘 뒤에 온 근무표는 더 나아도 쓰지 않고 알리지 않는다.
        cts.Cancel();
        Assert.False(refinement.Offer(none));
        Assert.Same(best, refinement.Best);

        Assert.Equal([better, best], reports.Select(r => r.Roster));
        Assert.Equal([Fairness(better), Fairness(best)], reports.Select(r => r.Fairness));
    }

    [Fact]
    public void SameRoster_ComparesEveryCell()
    {
        var roster = Roster("ONN", "D");
        Assert.True(CpSatSchedulerEngine.SameRoster(Roster("ONN", "D"), roster));
        Assert.False(CpSatSchedulerEngine.SameRoster(null, roster));
        Assert.False(CpSatSchedulerEngine.SameRoster(Roster("ONN", "O"), roster));
        Assert.False(CpSatSchedulerEngine.SameRoster(new Dictionary<uint, Dictionary<int, string>> { [1] = Days("ONN") }, roster));
        var shorter = Roster("ONN", "D");
        shorter[2].Remove(31);
        Assert.False(CpSatSchedulerEngine.SameRoster(shorter, roster));
    }

    [Fact]
    public void ProgressLog_ReportsTheReturnedRosterOnlyWhenItWasNotTheLastShown()
    {
        var progress = new List<ScheduleProgress>();
        var log = new ProgressLog(progress.Add);
        var balanced = Roster("ONN", "D");
        log.Report(new ScheduleProgress { SolutionCount = 1, Objective = double.PositiveInfinity, BestBound = double.NegativeInfinity, Assignments = Roster("D", "") });
        log.Report(new ScheduleProgress { SolutionCount = 2, Objective = 10, BestBound = 4, Assignments = balanced });

        // 내용이 같으면 다른 개체여도 다시 알리지 않는다.
        Assert.False(log.ReportIfNotShown(Roster("ONN", "D"), 1.5, 10, 4));
        Assert.Equal(2, progress.Count);

        // 보통 단계가 잡은 근무표 대신 최적이 증명된 다른 근무표를 돌려주면 다음 번호로 알린다.
        var proven = Roster("ONN", "E");
        Assert.True(log.ReportIfNotShown(proven, 2.5, 8, 8));
        var last = Assert.Single(progress.Skip(2));
        Assert.Equal(3, last.SolutionCount);
        Assert.Same(proven, last.Assignments);
        Assert.Equal(8, last.Objective);
        Assert.Equal(8, last.BestBound);
        Assert.Equal(2.5, last.ElapsedSeconds);
        Assert.Equal(3, log.Count);
        Assert.Same(proven, log.Shown);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("ko-KR")]
    public void BuildRefinement_KeepsTheSmallestBudgetExactly(string culture)
    {
        // 가장 작은 공정성 계산량(0.01)의 4분의 1은 0.0025다. 소수 셋째 자리에서 반올림하면 0.003이 되어 정한 몫보다 길게 푼다.
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            Assert.Equal(
                "random_seed:1 max_deterministic_time:0.0025 num_workers:1 relative_gap_limit:0",
                CpSatSolverSettings.BuildRefinement(1, 1, CpSatSolverSettings.RefinementBudget(CpSatSolverSettings.MinFairnessBudget)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}

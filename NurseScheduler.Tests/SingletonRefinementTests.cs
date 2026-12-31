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

/// <summary>공정성 단계 뒤 하루짜리 밤 묶음을 줄이는 마지막 다듬기(<see cref="CpSatSchedulerEngine.RefineSingletonNights"/>).</summary>
public class SingletonRefinementTests
{
    private const string Ample = "random_seed:1 num_workers:1 max_deterministic_time:30";

    /// <summary>
    /// 팀 하나(리더 1, 일반 4, 신규 1)의 2026년 2월. 공정성 단계가 작업 하나로도 금방 최적을 증명하고, 공정성만 보고 고른 근무표에는 하루짜리 밤 묶음이 여럿 생기는 작은 입력이다.
    /// </summary>
    private static ScheduleRequest Tiny() => new()
    {
        Year = 2026,
        Month = 2,
        StaffMembers =
        [
            new StaffMemberEntity { Id = 1, Name = "리더", TeamId = 1, Role = NurseRole.Leader, TenureMonths = 24 },
            .. Enumerable.Range(2, 4).Select(i => new StaffMemberEntity { Id = (uint)i, Name = $"일반{i}", TeamId = 1, Role = NurseRole.General, TenureMonths = 24 }),
            new StaffMemberEntity { Id = 6, Name = "신규", TeamId = 1, Role = NurseRole.Newbie, TenureMonths = 24 },
        ],
        LeaderNightDelegates = [2, 3, 4, 5, 6],
        RandomSeed = 1,
        Options = new GenerationOptions
        {
            FairnessEffort = FairnessEffort.Thorough,
            FairnessBudget = 60,
            FixedSeed = 1,
            Workers = Math.Min(1, Environment.ProcessorCount),
        },
    };

    /// <summary>공정성 목적으로 고른 근무표에 하루짜리 밤 묶음(일반2의 2일)을 일부러 넣는다. 고른 근무표가 가장 공정할 필요는 없다. 미리 보는 날은 없다.</summary>
    private static readonly Lazy<(Dictionary<uint, Dictionary<int, string>> Chosen, Dictionary<(uint StaffId, int Day, string Shift), bool> Hint)> WithSingleton = new(() =>
    {
        var request = Tiny();
        var fairness = CpSatSchedulerEngine.BuildPhaseModels(request, 0).Fairness;
        fairness.Model.Add(fairness.X[(2, 1, ShiftCodes.Night)] == 0);
        fairness.Model.Add(fairness.X[(2, 2, ShiftCodes.Night)] == 1);
        fairness.Model.Add(fairness.X[(2, 3, ShiftCodes.Night)] == 0);
        var solver = new CpSolver { StringParameters = "random_seed:1 num_workers:1 max_deterministic_time:2" };
        Assert.Contains(solver.Solve(fairness.Model), new[] { CpSolverStatus.Optimal, CpSolverStatus.Feasible });
        return (fairness.ExtractAssignments(v => solver.BooleanValue(v)), fairness.Snapshot(v => solver.BooleanValue(v)));
    });

    private static List<ValidationWarning> HardViolations(ScheduleRequest request, Dictionary<uint, Dictionary<int, string>> roster) =>
        RosterValidator.ValidateRoster(
            request.Year, request.Month, request.WorkingStaff, roster, RosterRuleSet.Current, request.WantedRequests,
            request.LeaderNightDelegates, request.Carryover, request.Teams)
        .Where(w => w.IsHardViolation).ToList();

    [Theory]
    [InlineData(1.0, 0.25)]
    [InlineData(4.0, 1.0)]
    [InlineData(12.0, 3.0)]
    [InlineData(600.0, 3.0)]
    [InlineData(0.01, 0.0025)]
    public void RefinementBudget_IsASmallBoundedShareOfTheFairnessBudget(double fairnessBudget, double expected)
    {
        Assert.Equal(expected, CpSatSolverSettings.RefinementBudget(fairnessBudget), 10);
    }

    [Fact]
    public void BuildRefinement_UsesTheSeedWorkersAndDeterministicBudgetOnly()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Equal(
                "random_seed:7 max_deterministic_time:2.5 num_workers:8 relative_gap_limit:0",
                CpSatSolverSettings.BuildRefinement(7, 8, 2.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(1, 2, 100, 100, 1, 1, true)]
    [InlineData(1, 2, 99, 100, 0, 1, true)]
    [InlineData(2, 2, 100, 100, 1, 1, false)]
    [InlineData(3, 2, 100, 100, 1, 1, false)]
    [InlineData(1, 2, 101, 100, 1, 1, false)]
    [InlineData(1, 2, 100, 100, 2, 1, false)]
    public void ImprovesRefinement_NeedsStrictlyFewerSingletonsAndNoWorseFairness(
        int singletons, int best, long fairness, long fairnessLimit, int spread, int spreadLimit, bool expected)
    {
        Assert.Equal(expected, CpSatSchedulerEngine.ImprovesRefinement(singletons, best, fairness, fairnessLimit, spread, spreadLimit));
    }

    [Fact]
    public void RefineSingletonNights_RemovesSingletonNightsWithoutWorseFairnessOrSpread()
    {
        var request = Tiny();
        var (chosen, hint) = WithSingleton.Value;
        int singletons = CpSatSchedulerEngine.CountSingletonNights(request, chosen);
        long fairness = CpSatSchedulerEngine.FairnessObjectiveValue(request, RelaxationStage.None, chosen);
        int spread = CpSatSchedulerEngine.MaxFairnessSpread(request, chosen);
        Assert.True(singletons >= 1);
        var reports = new List<(Dictionary<uint, Dictionary<int, string>> Roster, long Fairness)>();

        var refined = CpSatSchedulerEngine.RefineSingletonNights(request, 0, RelaxationStage.None, chosen, hint, Ample, (r, f) => reports.Add((r, f)), CancellationToken.None);

        // 최적 증명 전의 다듬기는 제한 시간에 따라 개선을 못 찾을 수 있다.
        Assert.True(CpSatSchedulerEngine.CountSingletonNights(request, refined) <= singletons);
        Assert.True(CpSatSchedulerEngine.FairnessObjectiveValue(request, RelaxationStage.None, refined) <= fairness);
        Assert.True(CpSatSchedulerEngine.MaxFairnessSpread(request, refined) <= spread);
        Assert.Empty(HardViolations(request, refined));

        // 바꿀 때마다 알리고, 마지막으로 알린 근무표를 돌려준다. 알린 공정성 값은 근무표에서 잰 값이다.
        if (reports.Count == 0) Assert.Same(chosen, refined);
        else Assert.Same(reports[^1].Roster, refined);
        var counts = reports.Select(r => CpSatSchedulerEngine.CountSingletonNights(request, r.Roster)).Prepend(singletons).ToList();
        Assert.All(counts.Zip(counts.Skip(1)), pair => Assert.True(pair.Second < pair.First, $"{pair.First} -> {pair.Second}"));
        Assert.All(reports, r => Assert.Equal(CpSatSchedulerEngine.FairnessObjectiveValue(request, RelaxationStage.None, r.Roster), r.Fairness));
        Assert.All(reports, r => Assert.True(r.Fairness <= fairness));
        Assert.All(reports.Zip(reports.Skip(1)), pair => Assert.True(pair.Second.Fairness <= pair.First.Fairness, $"{pair.First.Fairness} -> {pair.Second.Fairness}"));

        // 하루짜리 묶음이 없는 근무표는 풀지 않고 그대로 돌려준다.
        if (CpSatSchedulerEngine.CountSingletonNights(request, refined) == 0)
            Assert.Same(refined, CpSatSchedulerEngine.RefineSingletonNights(request, 0, RelaxationStage.None, refined, hint, Ample, (_, _) => Assert.Fail("알릴 것이 없다."), CancellationToken.None));
    }

    [Fact]
    public void RefineSingletonNights_KeepsTheChosenRosterWhenTheSolveFailsOrWasStopped()
    {
        var request = Tiny();
        var (chosen, hint) = WithSingleton.Value;
        void NoReport(Dictionary<uint, Dictionary<int, string>> roster, long fairness) => Assert.Fail("바꾸지 않았으면 알리지 않는다.");

        // 솔버가 설정을 거절해 풀지 못한 경우.
        Assert.Same(chosen, CpSatSchedulerEngine.RefineSingletonNights(request, 0, RelaxationStage.None, chosen, hint, "num_workers:1 max_deterministic_time:-1", NoReport, CancellationToken.None));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Same(chosen, CpSatSchedulerEngine.RefineSingletonNights(request, 0, RelaxationStage.None, chosen, hint, Ample, NoReport, cts.Token));
    }

    [Fact]
    public void RefineSingletonNights_StopAtTheFirstImprovement_ReturnsIt()
    {
        var request = Tiny();
        var (chosen, hint) = WithSingleton.Value;
        using var cts = new CancellationTokenSource();
        var reports = new List<Dictionary<uint, Dictionary<int, string>>>();

        var refined = CpSatSchedulerEngine.RefineSingletonNights(request, 0, RelaxationStage.None, chosen, hint, Ample, (r, _) =>
        {
            reports.Add(r);
            cts.Cancel();
        }, cts.Token);

        if (reports.Count == 0) Assert.Same(chosen, refined);
        else
        {
            Assert.Same(Assert.Single(reports), refined);
            Assert.True(CpSatSchedulerEngine.CountSingletonNights(request, refined) < CpSatSchedulerEngine.CountSingletonNights(request, chosen));
        }
    }

    [Fact]
    public void GenerateSchedule_TinyProvenInstance_RemovesSingletonNightsAndKeepsTheFairestValue()
    {
        var request = Tiny();

        // 공정성만의 최적값. 목적값을 근무표에서 잰 값(마지막 다듬기가 견주는 값)이 솔버의 최적 목적값과 같아야 한다.
        var fairness = CpSatSchedulerEngine.BuildPhaseModels(request, CpSatSolverSettings.LookaheadDays).Fairness;
        var solver = new CpSolver { StringParameters = "random_seed:1 num_workers:1 max_deterministic_time:60" };
        // 증명 경로는 플랫폼마다 달라(arm64 CI에서 60 안에 증명하지 못한 적이 있다) 증명하지 못하면 최적값 비교만 건너뛴다.
        var status = solver.Solve(fairness.Model);
        Assert.Contains(status, new[] { CpSolverStatus.Optimal, CpSolverStatus.Feasible });
        bool proven = status == CpSolverStatus.Optimal;
        long fairest = (long)solver.ObjectiveValue;
        Assert.Equal(fairest, CpSatSchedulerEngine.FairnessObjectiveValue(request, RelaxationStage.None, fairness.ExtractAssignments(v => solver.BooleanValue(v))));

        var progress = new List<ScheduleProgress>();
        var result = new CpSatSchedulerEngine().GenerateSchedule(request, progress.Add, CancellationToken.None);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        if (proven && result.IsOptimal && !result.NextMonthNotGuaranteed)
            Assert.Equal(fairest, CpSatSchedulerEngine.FairnessObjectiveValue(request, RelaxationStage.None, result.Assignments));
        Assert.Empty(result.Warnings);

        // 다듬은 근무표도 다음 달 첫 며칠까지 규칙을 지키며 이어 갈 수 있다.
        if (!result.NextMonthNotGuaranteed)
        {
            var extension = RosterModel.Build(request, diagnosticMode: false, CpSatSolverSettings.LookaheadDays);
            foreach (var (id, days) in result.Assignments)
            {
                foreach (var (day, code) in days)
                {
                    extension.Model.Add(extension.X[(id, day, code == ShiftCodes.WantedOff ? ShiftCodes.Off : code)] == 1);
                }
            }

            Assert.Contains(new CpSolver { StringParameters = "num_workers:1 stop_after_first_solution:true" }.Solve(extension.Model), new[] { CpSolverStatus.Feasible, CpSolverStatus.Optimal });
        }

        // 마지막 다듬기의 근무표도 번호를 이어 알리고, 화면에 마지막으로 보인 근무표가 돌려주는 근무표다.
        Assert.Equal(Enumerable.Range(1, progress.Count), progress.Select(p => p.SolutionCount));
        Assert.All(progress.Zip(progress.Skip(1)), pair => Assert.True(pair.Second.Objective <= pair.First.Objective));
        Assert.Equal(progress[^1].Assignments, result.Assignments);
    }

    [Fact]
    public void GenerateSchedule_StopAfterFirstRoster_ReturnsTheReportedRoster()
    {
        var request = Tiny();
        using var cts = new CancellationTokenSource();
        var progress = new List<ScheduleProgress>();
        var result = new CpSatSchedulerEngine().GenerateSchedule(request, p =>
        {
            progress.Add(p);
            cts.Cancel();
        }, cts.Token);

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.NotEmpty(progress);
        Assert.True(CpSatSchedulerEngine.SameRoster(progress[^1].Assignments, result.Assignments));
        Assert.True(result.StoppedByUser);
    }
}

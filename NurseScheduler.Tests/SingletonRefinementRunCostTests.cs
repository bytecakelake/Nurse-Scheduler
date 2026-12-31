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
/// 연속 근무일을 늘린 단계(#48)의 마지막 다듬기: 하루짜리 밤 묶음을 줄이면서 4일을 넘는 연속 근무의 비용(<see cref="RosterModel.RunCost"/>)을
/// 공정성 단계가 고른 근무표보다 늘리지 않는다. 다듬기 모델의 상한, 다듬기가 근무표를 바꾸는 조건, 실제로 연속 근무일을 늘린 달.
/// </summary>
public class SingletonRefinementRunCostTests
{
    private const int Year = 2026;

    private static List<StaffMemberEntity> Team() =>
        [.. Enumerable.Range(1, 6).Select(i => new StaffMemberEntity
        {
            Id = (uint)i,
            Name = $"직원{i}",
            Role = i == 1 ? NurseRole.Leader : i == 2 ? NurseRole.Newbie : NurseRole.General,
            TeamId = 1,
            MaxConsecutiveDays = 4,
            TenureMonths = 24,
        })];

    /// <summary>
    /// 직원 6명 한 팀의 2026년 7월. 리더와 신규가 1일 희망 휴무이고 일반 4명이 전월 말에 4일 연속 근무해서, 한도 4일로는 1일에 3명을 채울 수 없다.
    /// 연속 근무일 늘리기로만 근무표를 만들 수 있고 1일에 일하는 3명은 전월에서 이어진 5일째다.
    /// </summary>
    private static ScheduleRequest CarriedJuly()
    {
        var staff = Team();
        return new ScheduleRequest
        {
            Year = Year,
            Month = 7,
            StaffMembers = staff,
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            WantedRequests = [.. new uint[] { 1, 2 }.Select(id => new WantedOffEntity { StaffMemberId = id, Year = Year, Month = 7, Day = 1 })],
            Carryover = new uint[] { 3, 4, 5, 6 }.ToDictionary(id => id, id => new PreviousMonthCarryover
            {
                StaffMemberId = id,
                Last4DaysShifts = [ShiftCodes.Day, ShiftCodes.Day, ShiftCodes.Day, ShiftCodes.Day],
                ConsecutiveWorkDaysAtMonthEnd = 4,
            }),
            Options = new GenerationOptions
            {
                Workers = Math.Min(4, Environment.ProcessorCount),
                FixedSeed = 5,
                FairnessBudget = 4.0,
                Relaxation = new RelaxationOptions { Allowed = true },
            },
        };
    }

    /// <summary>6월 한 팀 6명: 리더와 신규가 26~30일 희망 휴무라 월말 며칠은 나머지 4명이 모두 일해야 한다(연속 근무일 늘리기로만 만들 수 있다).</summary>
    private static ScheduleRequest MonthEndJune(int seed)
    {
        var staff = Team();
        return new ScheduleRequest
        {
            Year = Year,
            Month = 6,
            StaffMembers = staff,
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            WantedRequests = [.. new uint[] { 1, 2 }.SelectMany(id => Enumerable.Range(26, 5).Select(d => new WantedOffEntity { StaffMemberId = id, Year = Year, Month = 6, Day = d }))],
            Options = new GenerationOptions
            {
                Workers = Math.Min(4, Environment.ProcessorCount),
                FixedSeed = seed,
                FairnessBudget = 4.0,
                Relaxation = new RelaxationOptions { Allowed = true },
            },
        };
    }

    /// <summary>엔진이 연속 근무일 늘리기로 푸는 첫 단계.</summary>
    private static RelaxationStage RunStage(ScheduleRequest request) => RelaxationPlanner.Attempts(request).First(s => s.RelaxRun);

    private static Dictionary<uint, Dictionary<int, string>> Solve(RosterModel built, string parameters)
    {
        var solver = new CpSolver { StringParameters = parameters };
        var status = solver.Solve(built.Model);
        Assert.True(status is CpSolverStatus.Optimal or CpSolverStatus.Feasible, $"solver status {status}");
        return built.ExtractAssignments(v => solver.BooleanValue(v));
    }

    private static CpSolverStatus SolveFixed(RosterModel built, Dictionary<uint, Dictionary<int, string>> roster)
    {
        foreach (var (id, days) in roster)
        {
            foreach (var (day, code) in days)
            {
                built.Model.Add(built.X[(id, day, code == ShiftCodes.WantedOff ? ShiftCodes.Off : code)] == 1);
            }
        }

        return new CpSolver { StringParameters = "num_workers:1 random_seed:1" }.Solve(built.Model);
    }

    [Fact]
    public void BuildRefinementModel_RunStage_CapsTheRunRefineExpression()
    {
        var request = CarriedJuly();
        var stage = RunStage(request);
        const long limit = 24;

        static List<(int[] Vars, long[] Coeffs, long[] Domain)> RunCaps(CpModel model)
        {
            var proto = model.Model;
            var run = proto.Variables.Select((v, i) => (v.Name, i)).Where(v => v.Name.StartsWith("run_over_") || v.Name.StartsWith("run_person_")).Select(v => v.i).ToHashSet();
            return [.. proto.Constraints
                .Where(c => c.Linear is { } l && l.Vars.Count == run.Count && l.Vars.All(run.Contains))
                .Select(c => (c.Linear.Vars.ToArray(), c.Linear.Coeffs.ToArray(), c.Linear.Domain.ToArray()))];
        }

        var built = CpSatSchedulerEngine.BuildRefinementModel(request, CpSatSolverSettings.LookaheadDays, stage, fairnessLimit: 1_000_000, spreadLimit: 31, runCostLimit: limit);
        var names = built.Model.Model.Variables.Select(v => v.Name).ToList();

        // 한도가 4일인 6명 모두의 비용 변수가 이번 달 날마다 있고, 그날 수에 7(6명 + 1)을, 직원 수에 1을 곱한 합(공정성 모델의 상한과 같은 식)이 한도 이하다.
        var cap = Assert.Single(RunCaps(built.Model));
        Assert.Equal(6 * 31 + 6, cap.Vars.Length);
        for (int k = 0; k < cap.Vars.Length; k++)
        {
            Assert.Equal(names[cap.Vars[k]].StartsWith("run_over_") ? 7 : 1, cap.Coeffs[k]);
        }

        Assert.Equal(limit, cap.Domain[^1]);
        Assert.True(cap.Domain[0] <= 0);

        // 한도를 주지 않거나 연속 근무일을 늘리지 않은 단계에는 상한이 없다.
        Assert.Empty(RunCaps(CpSatSchedulerEngine.BuildRefinementModel(request, CpSatSolverSettings.LookaheadDays, stage, 1_000_000, 31).Model));
        Assert.DoesNotContain(
            CpSatSchedulerEngine.BuildRefinementModel(request, 0, RelaxationStage.None, 1_000_000, 31, runCostLimit: limit).Model.Model.Variables,
            v => v.Name.StartsWith("run_"));
    }

    [Fact]
    public void BuildRefinementModel_RunStage_RejectsARosterAboveTheLimit_CountingTheCarryover()
    {
        // 직원 3이 10~14일에도 5일 이어서 근무하는 근무표를 만든다. 1일에 일하는 3명은 전월 4일에서 이어진 5일째라 그것도 센다.
        var request = CarriedJuly();
        var stage = RunStage(request);
        var feasibility = RosterModel.Build(request, diagnosticMode: false, CpSatSolverSettings.LookaheadDays, stage);
        foreach (int day in Enumerable.Range(10, 5))
        {
            feasibility.Model.Add(feasibility.X[(3, day, ShiftCodes.Off)] == 0);
        }

        var roster = Solve(feasibility, "random_seed:1 num_workers:1 stop_after_first_solution:true");
        long cost = RosterModel.RunCostOf(request, roster);
        Assert.True(cost >= 4 * 7 + 3, $"run cost {cost}");
        long fairness = CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, roster);
        int spread = CpSatSchedulerEngine.MaxFairnessSpread(request, roster);

        // 이번 달 칸을 모두 고정하고 다음 달 미리 보는 날은 풀게 둔다: 근무표로 센 비용 그대로는 되고, 하나라도 낮으면 안 된다.
        Assert.Equal(CpSolverStatus.Optimal, SolveFixed(CpSatSchedulerEngine.BuildRefinementModel(request, CpSatSolverSettings.LookaheadDays, stage, fairness, spread, cost), roster));
        Assert.Equal(CpSolverStatus.Infeasible, SolveFixed(CpSatSchedulerEngine.BuildRefinementModel(request, CpSatSolverSettings.LookaheadDays, stage, fairness, spread, cost - 1), roster));
    }

    private static Dictionary<int, string> Days(string pattern) =>
        Enumerable.Range(1, 31).ToDictionary(d => d, d => (d <= pattern.Length ? pattern[d - 1] : 'O') switch
        {
            'N' => ShiftCodes.Night,
            'D' => ShiftCodes.Day,
            _ => ShiftCodes.Off,
        });

    [Fact]
    public void SingletonRefinement_NeverTakesARosterWithMoreRunsThanTheChosenOne()
    {
        // 같은 팀 일반 둘(둘 다 추가 밤 근무자, 한도 4일)의 2026년 5월. 근무표를 바꾸는 조건만 보므로 근무표는 규칙을 지키지 않아도 된다.
        var request = new ScheduleRequest
        {
            Year = Year,
            Month = 5,
            StaffMembers =
            [
                new StaffMemberEntity { Id = 1, Name = "A", TeamId = 1, Role = NurseRole.General, MaxConsecutiveDays = 4, TenureMonths = 12 },
                new StaffMemberEntity { Id = 2, Name = "B", TeamId = 1, Role = NurseRole.General, MaxConsecutiveDays = 4, TenureMonths = 12 },
            ],
            LeaderNightDelegates = [1, 2],
        };
        var stage = new RelaxationStage(RemoveMid: false, OffDayDeviation: 0, RelaxRun: true);
        Dictionary<uint, Dictionary<int, string>> Roster(string first, string second) => new() { [1] = Days(first), [2] = Days(second) };

        var chosen = Roster("ONOONOONO", "");
        var longRuns = Roster("DDDDDONOONN", "DDDDDONOONN");  // 하루짜리 2개, 더 공정하지만 둘 다 5일 연속 근무한다.
        var shortRuns = Roster("DDDDOONOONN", "DDDDOONOONN"); // 하루짜리 2개, 고른 근무표보다 공정하고 4일까지만 이어서 근무한다.
        Assert.Equal(3, CpSatSchedulerEngine.CountSingletonNights(request, chosen));
        Assert.All(new[] { longRuns, shortRuns }, r => Assert.Equal(2, CpSatSchedulerEngine.CountSingletonNights(request, r)));
        Assert.True(CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, longRuns) < CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, chosen));
        Assert.True(CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, shortRuns) <= CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, chosen));
        Assert.True(CpSatSchedulerEngine.MaxFairnessSpread(request, longRuns) <= CpSatSchedulerEngine.MaxFairnessSpread(request, chosen));
        Assert.Equal(2 * 3 + 2, RosterModel.RunCostOf(request, longRuns));
        Assert.Equal(0, RosterModel.RunCostOf(request, shortRuns));

        var reports = new List<Dictionary<uint, Dictionary<int, string>>>();
        var refinement = new SingletonRefinement(request, stage, chosen, (r, _) => reports.Add(r), CancellationToken.None);
        Assert.Equal(0, refinement.RunCostLimit);

        Assert.False(refinement.Offer(longRuns));
        Assert.Same(chosen, refinement.Best);
        Assert.True(refinement.Offer(shortRuns));
        Assert.Equal([shortRuns], reports);
    }

    [Fact]
    public void RefineSingletonNights_RunRelaxedMonth_RemovesSingletonsWithoutMoreRuns()
    {
        // 실제 연속 근무 완화 달에서 두 하루짜리 밤 묶음을 고정한다. 솔버가 고른 나머지 배치에는 기대지 않는다.
        var request = MonthEndJune(seed: 3);
        var stage = RunStage(request);
        int lookahead = CpSatSolverSettings.LookaheadDays;
        var fairness = CpSatSchedulerEngine.BuildPhaseModels(request, lookahead, stage).Fairness;
        foreach (var (id, day) in new (uint, int)[] { (3, 6), (4, 12) })
        {
            fairness.Model.Add(fairness.X[(id, day - 1, ShiftCodes.Night)] == 0);
            fairness.Model.Add(fairness.X[(id, day, ShiftCodes.Night)] == 1);
            fairness.Model.Add(fairness.X[(id, day + 1, ShiftCodes.Night)] == 0);
        }

        var solver = new CpSolver { StringParameters = "random_seed:1 num_workers:1 stop_after_first_solution:true" };
        var status = solver.Solve(fairness.Model);
        Assert.True(status is CpSolverStatus.Optimal or CpSolverStatus.Feasible, $"solver status {status}");
        var chosen = fairness.ExtractAssignments(v => solver.BooleanValue(v));
        var hint = fairness.Snapshot(v => solver.BooleanValue(v));
        long chosenCost = RosterModel.RunCostOf(request, chosen);
        Assert.True(chosenCost > 0);
        Assert.True(CpSatSchedulerEngine.CountSingletonNights(request, chosen) >= 2);

        var reports = new List<Dictionary<uint, Dictionary<int, string>>>();
        var refined = CpSatSchedulerEngine.RefineSingletonNights(
            request, lookahead, stage, chosen, hint, $"random_seed:1 num_workers:{Math.Min(4, Environment.ProcessorCount)} max_deterministic_time:3", (r, _) => reports.Add(r), CancellationToken.None);

        Assert.True(CpSatSchedulerEngine.CountSingletonNights(request, refined) <= CpSatSchedulerEngine.CountSingletonNights(request, chosen));
        Assert.True(RosterModel.RunCostOf(request, refined) <= chosenCost);
        Assert.All(reports, r => Assert.True(RosterModel.RunCostOf(request, r) <= chosenCost, $"run cost {RosterModel.RunCostOf(request, r)} > {chosenCost}"));
        Assert.DoesNotContain(
            RosterValidator.ValidateRoster(
                request.Year, request.Month, request.WorkingStaff, refined, RosterRuleSet.Current, request.WantedRequests,
                request.LeaderNightDelegates, request.Carryover, request.Teams, relaxation: RelaxationPlanner.Used(request, stage, refined)),
            w => w.IsHardViolation);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void GenerateSchedule_RunRelaxedMonth_NoRosterAfterTheFirstHasMoreRuns(int seed)
    {
        // 첫 근무표는 4일을 넘는 연속 근무를 가장 적게 줄인 뒤의 것이고, 공정성 단계와 마지막 다듬기가 알리는 근무표는 그보다 늘지 않는다.
        var request = MonthEndJune(seed);
        var progress = new List<ScheduleProgress>();
        var result = new CpSatSchedulerEngine().GenerateSchedule(request, progress.Add, CancellationToken.None);

        Assert.True(result.IsFeasible, result.ErrorMessage + string.Join(" | ", result.DiagnosticBottlenecks));
        Assert.NotEmpty(result.Relaxation!.RunLengths);
        Assert.DoesNotContain(result.Warnings, w => w.IsHardViolation);

        long first = RosterModel.RunCostOf(request, progress[0].Assignments);
        Assert.True(first > 0);
        Assert.All(progress, p => Assert.True(RosterModel.RunCostOf(request, p.Assignments) <= first, $"#{p.SolutionCount} run cost {RosterModel.RunCostOf(request, p.Assignments)} > {first}"));
        Assert.True(RosterModel.RunCostOf(request, result.Assignments) <= first);
        Assert.True(CpSatSchedulerEngine.SameRoster(progress[^1].Assignments, result.Assignments));
    }
}

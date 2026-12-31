using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services.Errors;

namespace NurseScheduler.Services.Scheduler;

public class CpSatSchedulerEngine
{
    public ScheduleResult GenerateSchedule(ScheduleRequest request) =>
        GenerateSchedule(request, onProgress: null, CancellationToken.None);

    /// <summary>
    /// 근무표를 생성한다. 두 단계로 푼다.
    /// 1단계는 목적함수 없이 규칙을 모두 지키는 첫 근무표를 찾는다. 다음 달 첫 며칠(<see cref="CpSatSolverSettings.LookaheadDays"/>)도 이어 갈 수 있는 근무표를
    /// 먼저 찾고, 없으면(<see cref="ScheduleResult.NextMonthNotGuaranteed"/>) 그 조건 없이 찾는다. 후자는 시간·계산량 한도가 없고 멈춤으로만 멈춘다.
    /// 2단계는 공정성 목적을 더해 처음부터 다시 풀고, 공정성 단계(<see cref="GenerationOptions.FairnessEffort"/>)에 정한
    /// PC 속도와 상관없는 기준(최적 증명, 모든 비교 그룹 차이 1회 이하, 계산량)으로 끝난다.
    /// 2단계가 근무표를 고르고 멈춤 없이 끝나면 그 근무표의 공정성과 4일을 넘는 연속 근무(<see cref="RosterModel.RunCost"/>)를 나쁘게 하지 않는 범위에서
    /// 하루짜리 밤 묶음만 줄이는 마지막 다듬기(<see cref="RefineSingletonNights"/>)를 따로 푼다.
    /// 솔버가 더 나은 해를 찾을 때마다 <paramref name="onProgress"/>가 솔버 스레드에서 호출된다.
    /// <paramref name="cancellationToken"/>이 취소되면 탐색을 멈추고 그 시점의 최선해를 돌려준다(해가 아직 없으면 실패 결과).
    /// 돌려주는 근무표는 모두 규칙 검사기를 다시 거치고, 하드 제약 위반이 있으면 근무표 대신 내부 오류를 돌려준다.
    /// </summary>
    public ScheduleResult GenerateSchedule(
        ScheduleRequest request,
        Action<ScheduleProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        var result = new ScheduleResult
        {
            Year = request.Year,
            Month = request.Month
        };

        var optionIssues = CpSatSolverSettings.Validate(request.Options, Environment.ProcessorCount);
        if (optionIssues.Count > 0)
        {
            result.Error = GenerationErrors.InvalidSettings(optionIssues.Count);
            result.DiagnosticBottlenecks = optionIssues;
            return result;
        }

        // 1. 사전 점검: 풀기 전에 확실히 불가능한 조건을 사람이 읽을 수 있게 알려 준다.
        var (isValid, issues) = InfeasibilityDiagnostics.PreValidate(request);
        if (!isValid)
        {
            result.IsFeasible = false;
            result.PreCheckFailed = true;
            result.ErrorMessage = "스케줄을 만들 수 있는 조건이 갖춰지지 않았습니다. 아래 내용을 확인해 주세요.";
            result.DiagnosticBottlenecks = issues;
            return result;
        }

        int workers = CpSatSolverSettings.ResolveWorkers(request.Options, Environment.ProcessorCount);
        int seed = CpSatSolverSettings.ResolveSeed(request);
        result.Seed = seed;

        var elapsed = Stopwatch.StartNew();

        // 2. 첫 근무표: 규칙만 지키는 해를 찾는다. 휴무 합계가 휴무 기준을 지킬 수 있으면 완화 없이 한 번 풀고, 모자라면 허락한 완화를 정해진 순서로 하나씩 시도한다
        // (완화 없이는 합계만으로 이미 불가능이 증명되어 풀지 않는다). 다음 달 첫 며칠에도 이어 갈 수 있는 근무표를 지키는 것이 완화보다 앞서므로,
        // 모든 시도를 미리 보기와 함께 먼저 풀고, 하나도 없을 때만 미리 보기 없이 같은 순서로 다시 푼다.
        var tried = FindFirstRoster(request, seed, workers, cancellationToken);
        if (tried is null)
        {
            result.ErrorMessage = "모든 규칙을 지키는 근무표가 없습니다.";
            result.DiagnosticBottlenecks = FindConflicts(request, cancellationToken);
            return result;
        }

        if (tried.Status is not (CpSolverStatus.Feasible or CpSolverStatus.Optimal))
        {
            if (tried.Stopped || cancellationToken.IsCancellationRequested)
            {
                result.StoppedByUser = true;
                result.ErrorMessage = "스케줄을 하나도 찾기 전에 생성을 멈췄습니다.";
            }
            else
            {
                result.Error = GenerationErrors.ModelFailed(tried.Status.ToString(), "first", request.Year, request.Month);
            }

            return result;
        }

        var found = tried;
        var (feasibility, fairness, firstSolver, lookahead, stage) = (found.Feasibility, found.Fairness, found.Solver, found.Lookahead, found.Stage);
        result.NextMonthNotGuaranteed = lookahead == 0;

        var first = feasibility.ExtractAssignments(v => firstSolver.BooleanValue(v));
        if (stage.RelaxRun)
        {
            // 연속 근무일을 늘린 단계는 4일을 넘는 연속 근무를 가장 적게 한 근무표를 먼저 찾고, 공정성 단계는 그보다 나빠지지 않는 안에서만 다듬는다.
            first = RefineRuns(request, seed, workers, found, first, cancellationToken);
        }

        // 마지막 다듬기의 근무표도 이어서 알리므로 마지막으로 알린 번호와 근무표를 잡아 둔다.
        var progressLog = new ProgressLog(onProgress);

        // 지금 멈추면 이 근무표를 쓰므로 바로 알린다. 공정성은 아직 재지 않았다.
        progressLog.Report(new ScheduleProgress
        {
            SolutionCount = 1,
            ElapsedSeconds = elapsed.Elapsed.TotalSeconds,
            Objective = double.PositiveInfinity,
            BestBound = double.NegativeInfinity,
            Assignments = first
        });

        // 3. 공정성: 공정성 단계의 기준으로 끝난다. 첫 근무표를 힌트로 주면 탐색이 그 근처에 묶여 덜 공정해서(실측) 처음부터 풀고,
        // 첫 근무표는 이 단계가 근무표를 내기 전에 끝날 때만 쓴다.
        var built = fairness;

        int fairnessSafeGap = FairnessSafeGap(request, stage);
        double fairnessBudget = CpSatSolverSettings.ResolveFairnessBudget(request.Options);
        var solver = new CpSolver
        {
            StringParameters = CpSatSolverSettings.BuildFairness(seed, workers, fairnessSafeGap, fairnessBudget)
        };

        // 멈추라고 한 뒤에도 다른 작업이 찾은 근무표가 더 올 수 있다. 목적값은 낮아도 차이가 1회를 넘을 수 있으므로 고른 근무표를 따로 잡아 둔다.
        // 마지막 다듬기의 힌트로 쓰도록 고른 근무표의 미리 보는 날까지 함께 담는다.
        var reports = new FairnessReports(request, progressLog.Report);
        Dictionary<(uint StaffId, int Day, string Shift), bool>? balancedHint = null;
        var callback = new SolutionProgressCallback(cb =>
        {
            if (reports.Report(() => new ScheduleProgress
            {
                SolutionCount = cb.SolutionCount + 1,
                ElapsedSeconds = elapsed.Elapsed.TotalSeconds,
                Objective = cb.ObjectiveValue(),
                BestBound = cb.BestObjectiveBound(),
                Assignments = built.ExtractAssignments(v => cb.BooleanValue(v))
            }))
            {
                balancedHint ??= built.Snapshot(v => cb.BooleanValue(v));
                cb.StopSearch();
            }
        });

        var status = Solve(solver, built.Model, callback, cancellationToken);
        if (status is CpSolverStatus.Optimal or CpSolverStatus.Feasible)
        {
            (result.Assignments, result.StopReason) = ChooseFairnessRoster(
                status == CpSolverStatus.Optimal, built.ExtractAssignments(v => solver.BooleanValue(v)), reports.Balanced, cancellationToken.IsCancellationRequested);
            double bound = solver.BestObjectiveBound;

            // 보통 단계가 고른 근무표를 잡은 뒤에도 다른 작업이 최적을 증명하면 알리지 않은 그 근무표를 쓴다. 화면에 마지막으로 보인 근무표가 돌려주는 근무표와 같도록 그때는 한 번 더 알린다.
            progressLog.ReportIfNotShown(result.Assignments, elapsed.Elapsed.TotalSeconds, solver.ObjectiveValue, bound);

            // 4. 하루짜리 밤 묶음 줄이기: 공정성 단계와 같은 완화 단계로 풀고, 멈췄으면 풀지 않는다. 끝난 이유는 공정성 단계의 것이다
            // (이 단계는 공정성도, 연속 근무일을 늘린 단계의 4일을 넘는 연속 근무도 나쁘게 하지 않는다).
            var hint = ReferenceEquals(result.Assignments, reports.Balanced)
                ? balancedHint!
                : built.Snapshot(v => solver.BooleanValue(v));
            result.Assignments = RefineSingletonNights(
                request,
                lookahead,
                stage,
                result.Assignments,
                hint,
                CpSatSolverSettings.BuildRefinement(seed, workers, CpSatSolverSettings.RefinementBudget(fairnessBudget)),
                (assignments, fairnessValue) => progressLog.Report(new ScheduleProgress
                {
                    SolutionCount = progressLog.Count + 1,
                    ElapsedSeconds = elapsed.Elapsed.TotalSeconds,
                    Objective = fairnessValue,
                    BestBound = bound,
                    Assignments = assignments
                }),
                cancellationToken);
        }
        else if (status == CpSolverStatus.Unknown)
        {
            // 공정성 단계가 해를 내기 전에 멈췄거나 계산량을 다 썼다: 첫 근무표를 쓴다.
            result.Assignments = first;
            result.IsFairnessSkipped = true;
            result.StopReason = cancellationToken.IsCancellationRequested ? ScheduleStopReason.StoppedByUser : ScheduleStopReason.EffortLimit;
        }
        else
        {
            result.Error = GenerationErrors.ModelFailed(status.ToString(), "fairness", request.Year, request.Month);
            return result;
        }

        result.IsOptimal = result.StopReason == ScheduleStopReason.ProvenFairest;
        result.StoppedByUser = result.StopReason == ScheduleStopReason.StoppedByUser;
        result.Relaxation = RelaxationPlanner.Used(request, stage, result.Assignments);
        return Verify(result, request);
    }

    /// <summary>
    /// 공정성 단계가 일찍 멈춰도 공정성을 잃지 않는 격차. 팀 수는 그 달의 팀이어야 한다:
    /// 일하는 직원이 없는 지운 팀까지 세면 필요한 근무가 늘어 허용치가 커지고 공정성을 잃는다.
    /// </summary>
    internal static int FairnessSafeGap(ScheduleRequest request, RelaxationStage stage = default)
    {
        int teamCount = request.MonthTeams.Count;
        int staffCount = request.WorkingStaff.Count;
        var plan = RosterMath.PlanOffDays(request.Year, request.Month, staffCount, teamCount, stage);
        return CpSatSolverSettings.ComputeFairnessSafeGap(
            DateTime.DaysInMonth(request.Year, request.Month), staffCount, RosterMath.TotalWorkingShifts(request.Year, request.Month, teamCount, stage.RemoveMid),
            plan.Min, plan.Max);
    }

    /// <summary>
    /// 연속 근무일을 늘린 단계의 첫 근무표를 4일을 넘는 연속 근무가 가장 적은 근무표로 바꾼다(<see cref="RosterModel.RunCost"/>가 가장 작은 것, 계산량 <see cref="CpSatSolverSettings.RunRefineBudget"/>).
    /// 찾은 값(첫 근무표의 값보다 나쁘지 않다)은 공정성 모델의 상한으로 걸어, 공정성 단계가 4일을 넘는 연속 근무를 늘리지 못하게 한다.
    /// 목적에 넣지 않으므로 공정성 허용치(<see cref="FairnessSafeGap"/>)는 그대로 맞는다. 멈추면 첫 근무표를 그대로 쓴다.
    /// </summary>
    private static Dictionary<uint, Dictionary<int, string>> RefineRuns(
        ScheduleRequest request,
        int seed,
        int workers,
        FirstRoster found,
        Dictionary<uint, Dictionary<int, string>> first,
        CancellationToken cancellationToken)
    {
        long best = RosterModel.RunCostOf(request, first);
        var refine = RosterModel.Build(request, diagnosticMode: false, found.Lookahead, found.Stage);
        var bestAssignments = first;
        if (best > 0 && refine.RunCost() is { } cost)
        {
            refine.Model.Minimize(cost);
            var solver = new CpSolver
            {
                StringParameters = CpSatSolverSettings.BuildLookahead(seed, workers, CpSatSolverSettings.RunRefineBudget)
            };
            var status = Solve(solver, refine.Model, callback: null, cancellationToken);
            if (status is CpSolverStatus.Optimal or CpSolverStatus.Feasible)
            {
                var refined = refine.ExtractAssignments(v => solver.BooleanValue(v));
                long refinedCost = RosterModel.RunCostOf(request, refined);
                if (refinedCost < best)
                {
                    best = refinedCost;
                    bestAssignments = refined;
                }
            }
        }

        if (found.Fairness.RunCost() is { } bound)
        {
            found.Fairness.Model.Add(bound <= best);
        }

        return bestAssignments;
    }

    /// <summary>한 시도(완화 단계)의 첫 근무표 풀이 결과. 풀이가 멈췄으면 <see cref="Stopped"/>다.</summary>
    private sealed record FirstRoster(CpSolverStatus Status, bool Stopped, RosterModel Feasibility, RosterModel Fairness, CpSolver Solver, int Lookahead, RelaxationStage Stage);

    // 첫 근무표를 찾는다. 먼저 모든 시도(완화 단계)를 다음 달 첫 며칠을 이어 갈 수 있는 조건과 함께 풀고, 하나도 못 찾으면(불가능하거나 정한 계산량 안에 못 찾음)
    // 그 조건 없이 같은 순서로 한도 없이 푼다. 불가능 판정은 미리 보기 없는 풀이만 내리므로, 모두 불가능하면 null이다.
    // 멈췄거나 모델이 실패했으면 그 상태를 담은 결과를 돌려준다.
    private static FirstRoster? FindFirstRoster(ScheduleRequest request, int seed, int workers, CancellationToken cancellationToken)
    {
        // 연속 근무일 늘리기를 쓰는 시도는 그것을 쓰지 않는 앞의 시도가 모두 불가능으로 증명된 뒤에만 푼다(묶음마다 끝까지 풀어 본다).
        foreach (var segment in RelaxationPlanner.Segments(RelaxationPlanner.Attempts(request)))
        {
            if (FindFirstRoster(request, segment, seed, workers, cancellationToken) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static FirstRoster? FindFirstRoster(ScheduleRequest request, List<RelaxationStage> attempts, int seed, int workers, CancellationToken cancellationToken)
    {
        foreach (var attempt in attempts)
        {
            int lookahead = CpSatSolverSettings.LookaheadDays;
            var (feasibility, fairness) = BuildPhaseModels(request, lookahead, attempt);
            var solver = new CpSolver
            {
                StringParameters = CpSatSolverSettings.BuildLookahead(seed, workers, CpSatSolverSettings.LookaheadBudget)
            };
            var status = Solve(solver, feasibility.Model, callback: null, cancellationToken);
            switch (JudgeLookahead(status, cancellationToken.IsCancellationRequested))
            {
                case LookaheadOutcome.Use:
                    return new FirstRoster(status, false, feasibility, fairness, solver, lookahead, attempt);
                case LookaheadOutcome.Stopped:
                    return new FirstRoster(status, true, feasibility, fairness, solver, lookahead, attempt);
            }
        }

        foreach (var attempt in attempts)
        {
            var (feasibility, fairness) = BuildPhaseModels(request, 0, attempt);
            var solver = new CpSolver
            {
                StringParameters = CpSatSolverSettings.BuildFeasibility(seed, workers)
            };
            var status = Solve(solver, feasibility.Model, callback: null, cancellationToken);
            if (status != CpSolverStatus.Infeasible)
            {
                return new FirstRoster(status, false, feasibility, fairness, solver, 0, attempt);
            }
        }

        return null;
    }

    /// <summary>
    /// 취소할 수 있게 푼다. 풀이가 시작되기 전의 StopSearch는 효과가 없으므로, 이미 취소됐으면 풀지 않는다.
    /// </summary>
    private static CpSolverStatus Solve(CpSolver solver, CpModel model, SolutionProgressCallback? callback, CancellationToken cancellationToken)
    {
        // CP-SAT은 기본으로 푸는 동안 SIGINT를 가로채 스스로 멈추고 결과만 돌려준다. 그러면 명령줄의 Ctrl+C가 프로그램의 취소 처리를
        // 거치지 않으므로 끈다. 멈추는 일은 취소 토큰만 정한다.
        solver.StringParameters += " catch_sigint_signal:false";
        using var stop = cancellationToken.Register(() => solver.StopSearch());
        return cancellationToken.IsCancellationRequested ? CpSolverStatus.Unknown : solver.Solve(model, callback);
    }

    /// <summary>
    /// 모델과 별개인 규칙 검사기로 결과를 다시 검사한다. 하드 제약 위반이 하나라도 있으면 모델에 결함이 있다는 뜻이므로
    /// 근무표를 버리고 내부 오류를 돌려준다. 통과하면 남은 경고(하드 제약이 아닌 것)를 결과에 담는다.
    /// </summary>
    internal static ScheduleResult Verify(ScheduleResult result, ScheduleRequest request)
    {
        var warnings = RosterValidator.ValidateRoster(
            request.Year,
            request.Month,
            request.WorkingStaff,
            result.Assignments,
            RosterRuleSet.Current,
            request.WantedRequests,
            request.LeaderNightDelegates,
            request.Carryover,
            request.Teams,
            relaxation: result.Relaxation ?? RosterRelaxation.None);
        var violations = warnings.Where(w => w.IsHardViolation).ToList();
        if (violations.Count > 0)
        {
            return new ScheduleResult
            {
                Year = result.Year,
                Month = result.Month,
                Error = GenerationErrors.RuleCheckFailed(violations, result.Year, result.Month),
                DiagnosticBottlenecks = violations.Select(w => $"- {w.Message}").ToList()
            };
        }

        result.IsFeasible = true;
        result.Warnings = warnings;
        return result;
    }

    /// <summary>
    /// 사용자가 바꿀 수 있는 조건(희망 휴무, 추가 밤 근무자, 연속 근무 등)을 하나씩 켜고 끌 수 있게 만든 모델을 풀어,
    /// 함께 지킬 수 없는 조건 묶음을 찾는다. 근무표가 없다는 것이 이미 증명된 뒤에만 부르며, 정한 계산량을 넘기면 찾지 못했다고 알린다.
    /// </summary>
    internal static List<string> FindConflicts(
        ScheduleRequest request,
        CancellationToken cancellationToken,
        double budget = CpSatSolverSettings.ConflictSearchBudget)
    {
        var core = ConflictCore(request, RelaxationPlanner.Loosest(request), budget, cancellationToken);
        if (core is null)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return ["부딪히는 조건을 찾기 전에 멈췄습니다."];
            }

            // 허락한 완화를 모두 합친 모델에서 좁히지 못했다. 완화 단계마다 따로 찾으면 한 단계만으로도 부딪히는 조건(예: 휴무 상한보다 많은 희망 휴무)은 빨리 나온다.
            return FindConflictsPerStage(request, cancellationToken)
                ?? ["부딪히는 조건을 정해진 계산량 안에서 좁히지 못했습니다. 희망 휴무를 줄이거나 추가 밤 근무자를 늘린 뒤 다시 시도해 주세요."];
        }

        return core.Count == 0
            ? ["근무 인원 규칙(매일 팀별 낮·저녁·밤 1명, 월·금 M 1명)만으로도 근무표를 만들 수 없습니다. 팀별 인원과 역할을 확인해 주세요."]
            : ["다음 조건을 모두 함께 지킬 수는 없습니다. 이 중 일부(희망 휴무 날짜, 추가 밤 근무자 선택 등)를 조정해 주세요.", .. core];
    }

    // 한 완화 단계의 진단 모델이 불가능이라고 증명되면 부딪히는 조건의 이름들(정렬됨)을, 아니면(계산량을 넘겼거나 멈춤) null을 돌려준다.
    private static List<string>? ConflictCore(ScheduleRequest request, RelaxationStage stage, double budget, CancellationToken cancellationToken)
    {
        var built = RosterModel.Build(request, diagnosticMode: true, lookaheadDays: 0, stage: stage);
        built.Model.AddAssumptions(built.Groups.Keys.ToList());

        var solver = new CpSolver
        {
            StringParameters = CpSatSolverSettings.BuildConflictSearch(CpSatSolverSettings.ResolveSeed(request), budget)
        };
        if (Solve(solver, built.Model, callback: null, cancellationToken) != CpSolverStatus.Infeasible)
        {
            return null;
        }

        var core = solver.SufficientAssumptionsForInfeasibility().ToHashSet();
        return built.Groups
            .Where(g => core.Contains(g.Key.GetIndex()))
            .Select(g => $"- {g.Value}")
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// 합집합 모델에서 좁히지 못했을 때 완화 단계마다(<see cref="RelaxationPlanner.DiagnosisStages"/>의 고정된 순서) 짧은 계산량으로 따로 찾는다.
    /// 같은 조건이 나온 단계는 한 묶음으로 어느 완화를 쓴 경우인지 밝힌다. 한 단계도 증명하지 못하면 null이다.
    /// 어떤 단계가 부딪힌다고 해서 다른 완화를 쓴 경우도 그렇다는 뜻은 아니므로, 단계마다 이름을 붙이고 증명하지 못한 단계가 있으면 그것도 알린다.
    /// </summary>
    internal static List<string>? FindConflictsPerStage(ScheduleRequest request, CancellationToken cancellationToken)
    {
        // 단계가 합집합 모델과 같은 하나뿐이면(완화가 없는 달) 같은 탐색을 되풀이할 뿐이다.
        var stages = RelaxationPlanner.DiagnosisStages(request);
        if (stages.Count == 1 && stages[0].Stage == RelaxationPlanner.Loosest(request))
        {
            return null;
        }

        var groups = new List<(List<string> Names, List<string> Core)>();
        var unproven = new List<string>();
        foreach (var (name, stage) in stages)
        {
            var core = ConflictCore(request, stage, CpSatSolverSettings.StageConflictBudget, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (core is null)
            {
                unproven.Add(name);
                continue;
            }

            var same = groups.FirstOrDefault(g => g.Core.SequenceEqual(core));
            if (same.Names is not null)
            {
                same.Names.Add(name);
            }
            else
            {
                groups.Add(([name], core));
            }
        }

        if (groups.Count == 0)
        {
            return null;
        }

        var lines = new List<string> { "부딪히는 조건을 한 번에 좁히지 못해 완화마다 따로 찾았습니다. 아래 조건은 그 완화를 쓰더라도 함께 지킬 수 없습니다." };
        foreach (var (names, core) in groups)
        {
            lines.Add(core.Count == 0
                ? $"[{string.Join(", ", names)}] 근무 인원 규칙(매일 팀별 낮·저녁·밤 1명, 월·금 M 1명)만으로도 근무표를 만들 수 없습니다."
                : $"[{string.Join(", ", names)}] 다음 조건을 모두 함께 지킬 수는 없습니다.");
            lines.AddRange(core);
        }

        if (unproven.Count > 0)
        {
            lines.Add($"[{string.Join(", ", unproven)}]은(는) 정해진 계산량 안에서 좁히지 못했습니다.");
        }

        return lines;
    }

    /// <summary>보통 단계는 모든 비교 그룹의 차이가 1회 이하인 근무표를 찾으면 멈춘다. 다른 단계는 이 기준으로 멈추지 않는다.</summary>
    internal static bool StopsWhenBalanced(FairnessEffort effort, IReadOnlyDictionary<uint, Dictionary<int, string>> assignments, ScheduleRequest request) =>
        effort == FairnessEffort.Normal && MaxFairnessSpread(request, assignments) <= 1;

    /// <summary>
    /// 비교 그룹마다 근무별 횟수의 최댓값과 최솟값 차이를 재서 가장 큰 차이를 돌려준다. 평일·주말을 가리지 않고 모든 날의 근무를 똑같이 센다.
    /// 1 이하이면 모든 그룹에서 같은 대우를 받는다는 뜻이지만, 목적함수가 가장 작다는(가장 공정하다고 증명된) 뜻은 아니다.
    /// </summary>
    internal static int MaxFairnessSpread(ScheduleRequest request, IReadOnlyDictionary<uint, Dictionary<int, string>> assignments)
    {
        int spread = 0;
        foreach (var (shift, group) in FairnessGroups(request))
        {
            var counts = group.Select(s => assignments[s.Id].Values.Count(code => code == shift)).ToList();
            spread = Math.Max(spread, counts.Max() - counts.Min());
        }

        return spread;
    }

    /// <summary>
    /// 공정성 목적: 같은 비교 그룹 안에서 근무 형태별 횟수를 고르게, 그다음 총 근무일 수를 고르게.
    /// 비교 그룹:
    /// - 일반·신규는 팀 안에서 함께 비교한다(리더가 하지 않는 근무를 함께 나눠 맡는 구조).
    /// - 리더는 모든 팀의 리더끼리 비교한다.
    /// - 밤 근무(N)는 같은 팀 추가 밤 근무자 중 근속 월수가 같은 사람끼리 비교한다(근속이 같은 사람이 둘 이상인 묶음마다 그룹 하나).
    ///   근속이 다른 사람 사이의 순서와 1인 월 7회는 하드 제약이 정하므로 여기서 비교하지 않는다. 리더는 N이 4회로 고정이라 비교하지 않고,
    ///   근속 월수가 없는 사람은 사전 점검이 먼저 막으므로 뺀다.
    /// - M 근무는 모든 팀의 일반·신규끼리, 리더끼리 비교한다.
    /// 편차는 그룹의 실제 평균 대비로 잰다: |n·횟수_i − 그룹 합계|. 2명 미만인 그룹은 비교할 것이 없어 뺀다.
    /// </summary>
    internal static List<(string Shift, List<StaffMemberEntity> Members)> FairnessGroups(ScheduleRequest request)
    {
        var staff = request.WorkingStaff;
        var leaders = staff.Where(s => s.Role == NurseRole.Leader).ToList();
        var groups = new List<(string, List<StaffMemberEntity>)>();

        foreach (var team in staff.Where(s => s.Role != NurseRole.Leader).GroupBy(s => s.TeamId))
        {
            groups.Add((ShiftCodes.Day, team.ToList()));
            groups.Add((ShiftCodes.Evening, team.ToList()));
        }

        groups.Add((ShiftCodes.Day, leaders));

        foreach (var team in staff
            .Where(s => s.Role != NurseRole.Leader && s.TenureMonths is not null && request.LeaderNightDelegates.Contains(s.Id))
            .GroupBy(s => s.TeamId))
        {
            foreach (var equalTenure in team.GroupBy(s => s.TenureMonths))
            {
                groups.Add((ShiftCodes.Night, equalTenure.ToList()));
            }
        }

        groups.Add((ShiftCodes.Mid, staff.Where(s => s.Role != NurseRole.Leader).ToList()));
        groups.Add((ShiftCodes.Mid, leaders));

        return groups.Where(g => g.Item2.Count >= 2).ToList();
    }

    /// <summary>
    /// 공정성 단계의 결과와 끝난 이유를 정한다. 고른 근무표를 찾아 멈췄으면 그 뒤에 온 마지막 근무표 대신 그 근무표를 쓴다.
    /// 가장 공정하다고 증명된 근무표는 언제나 우선한다.
    /// </summary>
    internal static (Dictionary<uint, Dictionary<int, string>> Assignments, ScheduleStopReason Reason) ChooseFairnessRoster(
        bool proven,
        Dictionary<uint, Dictionary<int, string>> last,
        Dictionary<uint, Dictionary<int, string>>? balanced,
        bool cancelled) =>
        proven ? (last, ScheduleStopReason.ProvenFairest)
        : balanced is not null ? (balanced, ScheduleStopReason.Balanced)
        : (last, cancelled ? ScheduleStopReason.StoppedByUser : ScheduleStopReason.EffortLimit);

    /// <summary>두 근무표가 모든 직원의 모든 날에 같은 근무인지. 아직 알린 근무표가 없으면(<paramref name="shown"/>이 null) 다르다.</summary>
    internal static bool SameRoster(
        IReadOnlyDictionary<uint, Dictionary<int, string>>? shown,
        IReadOnlyDictionary<uint, Dictionary<int, string>> roster) =>
        shown is not null &&
        shown.Count == roster.Count &&
        roster.All(staff => shown.TryGetValue(staff.Key, out var days) &&
                            days.Count == staff.Value.Count &&
                            staff.Value.All(day => days.TryGetValue(day.Key, out var code) && code == day.Value));

    /// <summary>미리 보기 풀이의 결과로 이어 갈 길: 그 근무표를 쓰거나, 미리 보기 없이 다시 풀거나, 멈춘 채 끝낸다.</summary>
    internal enum LookaheadOutcome { Use, Fallback, Stopped }

    /// <summary>
    /// 미리 보기 풀이가 근무표를 못 찾은 것은 어떤 경우에도 이번 달이 불가능하다는 뜻이 아니다(미리 보기 조건만 못 맞췄을 수 있다).
    /// 그래서 멈춰 있으면 멈춘 채 끝내고, 아니면 미리 보기 없이 다시 푼다. 불가능 판정은 미리 보기 없는 풀이만 내린다.
    /// </summary>
    internal static LookaheadOutcome JudgeLookahead(CpSolverStatus status, bool cancelled) =>
        status is CpSolverStatus.Feasible or CpSolverStatus.Optimal ? LookaheadOutcome.Use
        : cancelled ? LookaheadOutcome.Stopped
        : LookaheadOutcome.Fallback;

    /// <summary>
    /// 첫 근무표 단계와 공정성 단계의 모델을 같은 미리 보기 일수와 완화 단계로 만든다. 공정성 모델의 목적은 <see cref="FairnessObjective"/> 하나다.
    /// </summary>
    internal static (RosterModel Feasibility, RosterModel Fairness) BuildPhaseModels(ScheduleRequest request, int lookaheadDays, RelaxationStage stage = default)
    {
        var fairness = RosterModel.Build(request, diagnosticMode: false, lookaheadDays, stage);
        fairness.Model.Minimize(FairnessObjective(fairness, request, stage));
        return (RosterModel.Build(request, diagnosticMode: false, lookaheadDays, stage), fairness);
    }

    /// <summary>
    /// 공정성 목적: 근무 형태별 공정성 편차 합 × <see cref="CpSatSolverSettings.FairnessWeight"/> + 총 근무일 편차 합.
    /// 총 근무일 편차는 완화 단계의 평균(<see cref="AverageWork"/>, M을 없앴으면 그만큼 적다)에서 잰다.
    /// 편차 변수는 실제 편차 이상이면 되므로, 이 식이 어떤 값 이하라는 제약은 실제 편차로 잰 값(<see cref="FairnessObjectiveValue"/>)이 그 값 이하라는 뜻이다.
    /// </summary>
    private static LinearExpr FairnessObjective(RosterModel built, ScheduleRequest request, RelaxationStage stage)
    {
        var model = built.Model;
        int days = built.DaysInMonth;
        var staff = request.WorkingStaff;
        var shiftPenalties = new List<IntVar>();

        foreach (var (shift, group) in FairnessGroups(request))
        {
            var counts = group.ToDictionary(s => s.Id, s => ShiftCount(built, s.Id, shift));
            var total = LinearExpr.Sum(counts.Values);
            int n = group.Count;
            foreach (var s in group)
            {
                var deviation = model.NewIntVar(0, (long)days * n, $"{shift}_fair_{s.Id}");
                model.Add(deviation >= counts[s.Id] * n - total);
                model.Add(deviation >= total - counts[s.Id] * n);
                shiftPenalties.Add(deviation);
            }
        }

        int average = AverageWork(request, stage);
        var workPenalties = new List<IntVar>();
        foreach (var s in staff)
        {
            var dev = model.NewIntVar(0, days, $"work_dev_{s.Id}");
            model.Add(dev >= built.WorkCount[s.Id] - average);
            model.Add(dev >= average - built.WorkCount[s.Id]);
            workPenalties.Add(dev);
        }

        return LinearExpr.Sum(shiftPenalties) * CpSatSolverSettings.FairnessWeight(days) + LinearExpr.Sum(workPenalties);
    }

    private static LinearExpr ShiftCount(RosterModel built, uint staffId, string shift) =>
        LinearExpr.Sum(Enumerable.Range(1, built.DaysInMonth).Select(d => built.X[(staffId, d, shift)]));

    /// <summary>총 근무일 편차를 재는 1인 평균 근무일 수. 완화 단계가 M을 없앴으면 그 달의 M 근무를 빼고 센다.</summary>
    private static int AverageWork(ScheduleRequest request, RelaxationStage stage) =>
        RosterMath.TotalWorkingShifts(request.Year, request.Month, request.MonthTeams.Count, stage.RemoveMid) / Math.Max(1, request.WorkingStaff.Count);

    /// <summary>
    /// 근무표의 공정성 목적값을 편차 그대로 잰다(<see cref="FairnessObjective"/>와 같은 식, 같은 완화 단계). 마지막 다듬기가 공정성을 나쁘게 하지 않았는지 이 값으로 견준다.
    /// </summary>
    internal static long FairnessObjectiveValue(ScheduleRequest request, RelaxationStage stage, IReadOnlyDictionary<uint, Dictionary<int, string>> assignments)
    {
        int days = DateTime.DaysInMonth(request.Year, request.Month);
        int Count(uint id, Func<string, bool> counted) => Enumerable.Range(1, days).Count(d => counted(assignments[id][d]));

        long shiftPenalty = 0;
        foreach (var (shift, group) in FairnessGroups(request))
        {
            var counts = group.Select(s => (long)Count(s.Id, code => code == shift)).ToList();
            long total = counts.Sum();
            shiftPenalty += counts.Sum(count => Math.Abs(count * counts.Count - total));
        }

        int average = AverageWork(request, stage);
        long workPenalty = request.WorkingStaff.Sum(s => (long)Math.Abs(Count(s.Id, ShiftCodes.IsWorking) - average));
        return shiftPenalty * CpSatSolverSettings.FairnessWeight(days) + workPenalty;
    }

    /// <summary>
    /// 마지막 다듬기: 공정성 단계가 고른 근무표에서 추가 밤 근무자의 하루짜리 밤 묶음을 줄인다. 공정성 목적은 그대로 두고 따로 푼다.
    /// 같은 규칙, 미리 보기 일수와 완화 단계(<paramref name="stage"/>, 공정성 단계가 쓴 것)로 새 모델을 만들어(<see cref="BuildRefinementModel"/>) 공정성 목적값이 고른 근무표의 실제 값 이하이고
    /// 비교 그룹의 차이가 고른 근무표의 가장 큰 차이 이하이고, 4일을 넘는 연속 근무의 비용(<see cref="RosterModel.RunCost"/>)이 고른 근무표의 값(<see cref="RosterModel.RunCostOf"/>) 이하인
    /// 근무표만 허용하고, 고른 근무표(미리 보는 날 포함)를 힌트로 준다.
    /// 찾은 근무표는 <see cref="SingletonRefinement.Offer"/>가 견주어 바꿀지 정하고, 바꿀 때마다 <paramref name="onImproved"/>로 그 근무표와 공정성 목적값을 알린다.
    /// 멈추거나 계산량을 다 쓰거나 풀이가 실패하면 그때까지 바꾼 근무표, 없으면 고른 근무표를 그대로 돌려준다. 하루짜리 묶음이 없거나 이미 멈췄으면 풀지 않는다.
    /// </summary>
    internal static Dictionary<uint, Dictionary<int, string>> RefineSingletonNights(
        ScheduleRequest request,
        int lookaheadDays,
        RelaxationStage stage,
        Dictionary<uint, Dictionary<int, string>> chosen,
        IReadOnlyDictionary<(uint StaffId, int Day, string Shift), bool> hint,
        string parameters,
        Action<Dictionary<uint, Dictionary<int, string>>, long>? onImproved,
        CancellationToken cancellationToken)
    {
        var refinement = new SingletonRefinement(request, stage, chosen, onImproved, cancellationToken);
        if (refinement.Singletons == 0 || cancellationToken.IsCancellationRequested)
        {
            return chosen;
        }

        var built = BuildRefinementModel(request, lookaheadDays, stage, refinement.FairnessLimit, refinement.SpreadLimit, refinement.RunCostLimit);
        foreach (var (key, value) in hint)
        {
            built.Model.AddHint(built.X[key], value);
        }

        var callback = new SolutionProgressCallback(cb =>
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                refinement.Offer(built.ExtractAssignments(v => cb.BooleanValue(v)));
            }
        });

        Solve(new CpSolver { StringParameters = parameters }, built.Model, callback, cancellationToken);
        return refinement.Best;
    }

    /// <summary>
    /// 마지막 다듬기가 근무표를 바꾸는 조건: 하루짜리 밤 묶음이 지금까지의 근무표보다 적고, 공정성 목적값이 지금까지의 근무표(처음에는 공정성 단계가 고른 근무표)보다 크지 않고,
    /// 비교 그룹의 가장 큰 차이가 공정성 단계가 고른 근무표보다 크지 않다.
    /// </summary>
    internal static bool ImprovesRefinement(int singletons, int bestSingletons, long fairness, long fairnessLimit, int spread, int spreadLimit) =>
        singletons < bestSingletons && fairness <= fairnessLimit && spread <= spreadLimit;

    /// <summary>
    /// 마지막 다듬기의 모델. 하드 제약은 같은 완화 단계의 <see cref="RosterModel.Build"/> 그대로이고, 공정성 목적식(<see cref="FairnessObjective"/>, 같은 가중치와 평균)을 <paramref name="fairnessLimit"/> 이하로,
    /// 비교 그룹마다 근무 횟수의 차이를 <paramref name="spreadLimit"/> 이하로, 연속 근무일을 늘린 단계면 4일을 넘는 연속 근무의 비용(<see cref="RosterModel.RunCost"/>, 공정성 모델의 상한과 같은 식)을
    /// <paramref name="runCostLimit"/> 이하로 묶은 뒤 하루짜리 밤 묶음 수만 줄인다. 비용 변수는 실제 값 이상이면 되므로 이 상한은 근무표로 센 값(<see cref="RosterModel.RunCostOf"/>)이 그 값 이하라는 뜻이다.
    /// <paramref name="runCostLimit"/>이 null이면 그 상한을 걸지 않는다.
    /// </summary>
    internal static RosterModel BuildRefinementModel(
        ScheduleRequest request, int lookaheadDays, RelaxationStage stage, long fairnessLimit, int spreadLimit, long? runCostLimit = null)
    {
        var built = RosterModel.Build(request, diagnosticMode: false, lookaheadDays, stage);
        var model = built.Model;
        model.Add(FairnessObjective(built, request, stage) <= fairnessLimit);
        if (runCostLimit is { } runLimit && built.RunCost() is { } runCost)
        {
            model.Add(runCost <= runLimit);
        }

        var groups = FairnessGroups(request);
        for (int i = 0; i < groups.Count; i++)
        {
            var (shift, members) = groups[i];
            var low = model.NewIntVar(0, built.DaysInMonth, $"spread_low_{i}");
            foreach (var s in members)
            {
                var count = ShiftCount(built, s.Id, shift);
                model.Add(count >= low);
                model.Add(count <= low + spreadLimit);
            }
        }

        model.Minimize(LinearExpr.Sum(AddSingletonNightPenalties(built, request)));
        return built;
    }

    /// <summary>하루짜리 밤 묶음을 세는 직원: 리더가 아닌 추가 밤 근무자.</summary>
    private static IEnumerable<StaffMemberEntity> SingletonNightStaff(ScheduleRequest request) =>
        request.WorkingStaff.Where(s => s.Role != NurseRole.Leader && request.LeaderNightDelegates.Contains(s.Id));

    /// <summary>
    /// 하루짜리 밤 묶음을 세기 시작하는 날. 첫날은 전월 마지막 날의 근무가 알려져 있고 밤 근무가 아닐 때만 센다(전월 밤 근무와 이어지면 같은 묶음이다).
    /// 마지막 날은 다음 달로 이어질 수 있어 세지 않는다.
    /// </summary>
    private static int FirstSingletonDay(ScheduleRequest request, StaffMemberEntity staff) =>
        request.Carryover.TryGetValue(staff.Id, out var carry) && carry.HasKnownPreviousMonthLastDay && carry.ConsecutiveNightsAtMonthEnd == 0 ? 1 : 2;

    /// <summary>근무표의 하루짜리 밤 묶음 수(<see cref="AddSingletonNightPenalties"/>와 같은 날을 센다).</summary>
    internal static int CountSingletonNights(ScheduleRequest request, IReadOnlyDictionary<uint, Dictionary<int, string>> assignments)
    {
        int days = DateTime.DaysInMonth(request.Year, request.Month);
        int count = 0;
        foreach (var s in SingletonNightStaff(request))
        {
            bool Night(int d) => assignments[s.Id][d] == ShiftCodes.Night;
            for (int d = FirstSingletonDay(request, s); d < days; d++)
            {
                if (Night(d) && !(d > 1 && Night(d - 1)) && !Night(d + 1))
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>추가 밤 근무자의 이번 달 안에서 끝나는 하루짜리 밤 묶음마다 변수 하나(묶음이면 1 이상). 마지막 다듬기의 목적에만 쓴다.</summary>
    internal static List<IntVar> AddSingletonNightPenalties(RosterModel built, ScheduleRequest request)
    {
        var penalties = new List<IntVar>();
        foreach (var s in SingletonNightStaff(request))
        {
            for (int d = FirstSingletonDay(request, s); d < built.DaysInMonth; d++)
            {
                var single = built.Model.NewBoolVar($"single_night_{s.Id}_{d}");
                var night = built.X[(s.Id, d, ShiftCodes.Night)];
                var next = built.X[(s.Id, d + 1, ShiftCodes.Night)];
                if (d == 1)
                    built.Model.Add(single >= night - next);
                else
                    built.Model.Add(single >= night - built.X[(s.Id, d - 1, ShiftCodes.Night)] - next);
                penalties.Add(single);
            }
        }

        return penalties;
    }
}

/// <summary>
/// 근무 규칙을 CP-SAT 모델로 옮긴다. 진단 모드에서는 사용자가 바꿀 수 있는 조건마다 켜고 끄는 변수를 붙여,
/// 불가능할 때 어떤 조건들이 부딪히는지 솔버가 알려 줄 수 있게 한다.
/// </summary>
internal sealed class RosterModel
{
    public required CpModel Model { get; init; }
    public required int DaysInMonth { get; init; }
    public required Dictionary<(uint StaffId, int Day, string Shift), BoolVar> X { get; init; }
    public required Dictionary<uint, IntVar> WorkCount { get; init; }

    /// <summary>진단 모드의 조건 묶음(켜고 끄는 변수 → 사용자에게 보여 줄 설명).</summary>
    public Dictionary<BoolVar, string> Groups { get; } = [];

    public required IReadOnlyList<StaffMemberEntity> StaffList { get; init; }
    public required HashSet<(uint StaffId, int Day)> WantedDays { get; init; }

    /// <summary>연속 근무일을 늘린 모델에서, 직원마다 연속 근무가 4일을 넘는 날(5일째부터)을 세는 변수. 한도를 늘린 직원이 없거나 진단 모드이면 비어 있다.</summary>
    public List<BoolVar> RunExcess { get; } = [];

    /// <summary>연속 근무일을 늘린 모델에서, 연속 근무가 4일을 넘는 날이 하루라도 있는 직원을 세는 변수.</summary>
    public List<BoolVar> RunPeople { get; } = [];

    /// <summary>
    /// 4일을 넘는 연속 근무의 비용: 그런 날의 수가 먼저, 그다음 그런 직원 수(날 수에 직원 수 + 1을 곱해 먼저 본다). 한도를 늘린 직원이 없으면 null이다.
    /// 근무표로 세는 <see cref="RunCostOf"/>와 같은 값이다.
    /// </summary>
    public LinearExpr? RunCost() =>
        RunPeople.Count == 0 ? null : LinearExpr.Sum(RunExcess) * (RunPeople.Count + 1) + LinearExpr.Sum(RunPeople);

    /// <summary>
    /// 근무표에서 센 <see cref="RunCost"/>. 한도가 4일인 직원마다 이번 달 날 가운데 그날까지 5일 이상 이어서 근무한 날(전월에서 이어진 일수 포함)의 수와,
    /// 그런 날이 있는 직원 수를 센다.
    /// </summary>
    public static long RunCostOf(ScheduleRequest request, IReadOnlyDictionary<uint, Dictionary<int, string>> assignments)
    {
        int days = DateTime.DaysInMonth(request.Year, request.Month);
        var eligible = request.WorkingStaff.Where(s => s.MaxConsecutiveDays == RelaxationOptions.StandardConsecutiveDays && assignments.ContainsKey(s.Id)).ToList();
        long excess = 0;
        long people = 0;
        foreach (var staff in eligible)
        {
            int run = request.Carryover.TryGetValue(staff.Id, out var carry) ? carry.ConsecutiveWorkDaysAtMonthEnd : 0;
            long mine = 0;
            for (int day = 1; day <= days; day++)
            {
                run = ShiftCodes.IsWorking(assignments[staff.Id].GetValueOrDefault(day, ShiftCodes.Off)) ? run + 1 : 0;
                if (run > RelaxationOptions.StandardConsecutiveDays)
                {
                    mine++;
                }
            }

            excess += mine;
            people += mine > 0 ? 1 : 0;
        }

        return excess * (eligible.Count + 1) + people;
    }

    /// <summary>모든 근무 변수(미리 보는 날 포함)의 값. 같은 요청과 미리 보기 일수로 만든 다른 모델의 힌트로 쓴다.</summary>
    public Dictionary<(uint StaffId, int Day, string Shift), bool> Snapshot(Func<BoolVar, bool> isAssigned) =>
        X.ToDictionary(p => p.Key, p => isAssigned(p.Value));

    public Dictionary<uint, Dictionary<int, string>> ExtractAssignments(Func<BoolVar, bool> isAssigned)
    {
        var assignments = new Dictionary<uint, Dictionary<int, string>>(StaffList.Count);
        foreach (var staff in StaffList)
        {
            var dayMap = new Dictionary<int, string>(DaysInMonth);
            for (int d = 1; d <= DaysInMonth; d++)
            {
                string assigned = ShiftCodes.Off;
                foreach (var shift in ShiftCodes.AllShifts)
                {
                    if (isAssigned(X[(staff.Id, d, shift)]))
                    {
                        assigned = shift;
                        break;
                    }
                }

                if (assigned == ShiftCodes.Off && WantedDays.Contains((staff.Id, d)))
                {
                    assigned = ShiftCodes.WantedOff;
                }

                dayMap[d] = assigned;
            }

            assignments[staff.Id] = dayMap;
        }

        return assignments;
    }

    /// <summary>
    /// 규칙을 모델로 옮긴다. <paramref name="lookaheadDays"/>가 있으면 다음 달 첫 며칠을 같은 규칙으로 이어서 모델에 넣는다.
    /// 그 날들은 근무표에 담지 않고 월 단위 규칙(리더 밤 근무 4회, 월 휴무 균등, 근무 횟수, 공정성)에도 세지 않으며,
    /// 이번 달 마지막 날의 근무가 다음 달 초에 규칙을 지킬 수 없게 만들지 않는지만 본다.
    /// 다음 달의 희망 휴무가 요청에 있으면 그 날도 반영한다.
    /// <paramref name="stage"/>는 휴무 기준 완화의 한 단계다. M 없애기는 이번 달 날짜의 M만 없애고(미리 보는 날은 다음 달 달력의 M을 그대로 둔다),
    /// 휴무 줄이기는 1인당 휴무 범위를 바꾼다.
    /// </summary>
    public static RosterModel Build(ScheduleRequest request, bool diagnosticMode, int lookaheadDays = 0, RelaxationStage stage = default)
    {
        int days = DateTime.DaysInMonth(request.Year, request.Month);
        int horizon = days + lookaheadDays;
        var firstDay = new DateTime(request.Year, request.Month, 1);
        var nextMonth = firstDay.AddMonths(1);
        var model = new CpModel();
        var staffList = request.WorkingStaff;
        var shifts = ShiftCodes.AllShifts; // D, E, N, M, OFF

        var x = new Dictionary<(uint, int, string), BoolVar>();
        foreach (var staff in staffList)
        {
            for (int d = 1; d <= horizon; d++)
            {
                foreach (var shift in shifts)
                {
                    x[(staff.Id, d, shift)] = model.NewBoolVar($"x_{staff.Id}_{d}_{shift}");
                }
            }
        }

        // 이번 달이 마지막 근무 달인 직원은 다음 달에 일하지 않으므로, 미리 보는 날에는 쉬는 것으로 두고 다음 달 사람 수에 세지 않는다.
        // 그렇지 않으면 다음 달을 이어 갈 수 있다는 확인이 다음 달에 없을 사람을 믿고 내려진다. 다음 달 희망 휴무도 그 직원 것은 쓰지 않는다.
        var leaving = lookaheadDays == 0
            ? []
            : staffList.Where(s => !StaffRoster.WorksIn(s, nextMonth.Year, nextMonth.Month)).Select(s => s.Id).ToHashSet();

        var wantedDays = request.WantedRequests
            .Where(w => w.Year == request.Year && w.Month == request.Month && w.Day >= 1 && w.Day <= days)
            .Select(w => (w.StaffMemberId, w.Day))
            .Concat(request.WantedRequests
                .Where(w => w.Year == nextMonth.Year && w.Month == nextMonth.Month && w.Day >= 1 && w.Day <= lookaheadDays && !leaving.Contains(w.StaffMemberId))
                .Select(w => (w.StaffMemberId, Day: days + w.Day)))
            .ToHashSet();

        var built = new RosterModel
        {
            Model = model,
            DaysInMonth = days,
            X = x,
            WorkCount = [],
            StaffList = staffList,
            WantedDays = wantedDays,
        };

        var groupVars = new Dictionary<string, BoolVar>();

        // 진단 모드에서만 조건 묶음 변수를 만든다. 일반 모드에서는 null(항상 적용).
        BoolVar? Group(string key, string label)
        {
            if (!diagnosticMode)
            {
                return null;
            }

            if (!groupVars.TryGetValue(key, out var v))
            {
                v = model.NewBoolVar($"grp_{key}");
                groupVars[key] = v;
                built.Groups[v] = label;
            }

            return v;
        }

        void Add(BoundedLinearExpression expression, BoolVar? group)
        {
            var constraint = model.Add(expression);
            if (group is not null)
            {
                constraint.OnlyEnforceIf(group);
            }
        }

        LinearExpr Work(uint id, int d) =>
            x[(id, d, ShiftCodes.Day)] + x[(id, d, ShiftCodes.Evening)] + x[(id, d, ShiftCodes.Night)] + x[(id, d, ShiftCodes.Mid)];

        // 1. 하루에 근무 하나
        foreach (var staff in staffList)
        {
            for (int d = 1; d <= horizon; d++)
            {
                model.Add(LinearExpr.Sum(shifts.Select(s => x[(staff.Id, d, s)])) == 1);
            }

            if (leaving.Contains(staff.Id))
            {
                for (int d = days + 1; d <= horizon; d++)
                {
                    model.Add(x[(staff.Id, d, ShiftCodes.Off)] == 1);
                }
            }

            var workCount = model.NewIntVar(0, days, $"work_count_{staff.Id}");
            model.Add(workCount == LinearExpr.Sum(Enumerable.Range(1, days).Select(d => Work(staff.Id, d))));
            built.WorkCount[staff.Id] = workCount;
        }

        // 2. 매일 팀별 낮·저녁·밤 1명씩(바꿀 수 없는 기본 규칙). 직원이 없는 팀은 합이 0이라 1이 될 수 없으므로 사전 점검이 먼저 알린다.
        // 미리 보는 날에는 다음 달에 있는 팀만 채운다. 지운 팀은 마지막 직원이 이번 달에 떠나면 다음 달에 없고, 그 팀 직원은 쉬는 것으로 둔다.
        var teams = request.MonthTeams;
        var nextTeamIds = lookaheadDays == 0
            ? []
            : TeamRoster.Resolve(request.Teams, staffList, nextMonth.Year, nextMonth.Month).Select(t => t.Id).ToHashSet();
        foreach (var team in teams)
        {
            var members = staffList.Where(s => s.TeamId == team.Id).ToList();
            int teamHorizon = nextTeamIds.Contains(team.Id) ? horizon : days;
            for (int d = 1; d <= teamHorizon; d++)
            {
                foreach (var shift in new[] { ShiftCodes.Day, ShiftCodes.Evening, ShiftCodes.Night })
                {
                    model.Add(LinearExpr.Sum(members.Select(s => x[(s.Id, d, shift)])) == 1);
                }
            }
        }

        // 3. M 근무: 월·금 정확히 1명, 다른 날 0명
        for (int d = 1; d <= horizon; d++)
        {
            var date = firstDay.AddDays(d - 1);
            var mids = LinearExpr.Sum(staffList.Select(s => x[(s.Id, d, ShiftCodes.Mid)]));
            bool midDay = RosterMath.IsMidShiftDay(date.Year, date.Month, date.Day);
            if (stage.Union && d <= days)
            {
                // 불가능 진단: 어느 완화 단계에서든 M이 없을 수 있으므로 이번 달의 월·금은 0~1명으로 둔다.
                model.Add(mids <= (midDay ? 1 : 0));
                continue;
            }

            bool midRequired = midDay && !(stage.RemoveMid && d <= days);
            model.Add(mids == (midRequired ? 1 : 0));
        }

        // 4. 역할: 리더는 저녁 근무 없음, 밤 근무 정확히 4회(2일 연속 2번). 추가 밤 근무자가 아닌 일반·신규는 밤 근무 없음.
        foreach (var staff in staffList)
        {
            if (staff.Role == NurseRole.Leader)
            {
                for (int d = 1; d <= horizon; d++)
                {
                    model.Add(x[(staff.Id, d, ShiftCodes.Evening)] == 0);
                }

                var g = Group($"leader_nights_{staff.Id}", $"리더 '{staff.Name}'의 밤 근무 4회(2일 연속 2번)");
                Add(LinearExpr.Sum(Enumerable.Range(1, days).Select(d => x[(staff.Id, d, ShiftCodes.Night)])) == 4, g);

                // 밤 근무는 2일 연속 묶음이다. 묶음 변수는 다음 달 첫 며칠(미리 보는 날)까지 만든다.
                var pairs = new List<BoolVar>();
                for (int d = 1; d < horizon; d++)
                {
                    var pair = model.NewBoolVar($"leader_pair_{staff.Id}_{d}");
                    pairs.Add(pair);
                    model.Add(pair <= x[(staff.Id, d, ShiftCodes.Night)]);
                    model.Add(pair <= x[(staff.Id, d + 1, ShiftCodes.Night)]);
                    model.Add(pair >= x[(staff.Id, d, ShiftCodes.Night)] + x[(staff.Id, d + 1, ShiftCodes.Night)] - 1);
                }

                Add(LinearExpr.Sum(pairs.Take(days - 1)) == 2, g);
                for (int i = 0; i + 1 < pairs.Count; i++)
                {
                    Add(pairs[i] + pairs[i + 1] <= 1, g);
                }

                // 미리 보는 날: 다음 달에도 밤 근무는 4회 안의 2일 연속 묶음이므로, 첫 며칠의 밤 근무도 그 안에 들어야 한다.
                // 묶음의 짝이 미리 보는 날 밖에 있을 수 있어 마지막 날은 짝을 요구하지 않고, 1일의 짝은 2일뿐이다(전월 마지막 날과는 묶이지 않는다).
                if (lookaheadDays > 0)
                {
                    // 아래 짝 규칙, 밤 근무 뒤 휴무, 밤 근무 묶음 사이 근무일만으로는 미리 보는 날이 11일 이상일 때부터 4회를 넘을 수 있으므로, 이 한도는 그때부터 의미가 있다.
                    Add(LinearExpr.Sum(Enumerable.Range(days + 1, lookaheadDays).Select(d => x[(staff.Id, d, ShiftCodes.Night)])) <= 4, g);
                    for (int d = days + 1; d < horizon; d++)
                    {
                        var partner = d == days + 1
                            ? x[(staff.Id, d + 1, ShiftCodes.Night)]
                            : x[(staff.Id, d - 1, ShiftCodes.Night)] + x[(staff.Id, d + 1, ShiftCodes.Night)];
                        Add(x[(staff.Id, d, ShiftCodes.Night)] <= partner, g);
                    }
                }
            }
            else if (!request.LeaderNightDelegates.Contains(staff.Id))
            {
                var g = Group($"no_night_{staff.Id}", $"'{staff.Name}'의 밤 근무 제외(추가 밤 근무자로 선택하지 않음)");
                for (int d = 1; d <= horizon; d++)
                {
                    Add(x[(staff.Id, d, ShiftCodes.Night)] == 0, g);
                }
            }
        }

        AddNightLimits(request, built, staffList, days, Group, Add);

        // 5. 희망 휴무: 반드시 휴무, 전날 밤 근무 금지(전월 마지막 날 포함)
        foreach (var staffGroup in wantedDays.GroupBy(w => w.StaffMemberId))
        {
            var staff = staffList.FirstOrDefault(s => s.Id == staffGroup.Key);
            if (staff is null)
            {
                continue;
            }

            var daysText = string.Join(", ", staffGroup.Select(w => w.Day).Order());
            var g = Group($"wanted_{staff.Id}", $"'{staff.Name}'의 희망 휴무({daysText}일)");
            foreach (var (_, day) in staffGroup)
            {
                Add(x[(staff.Id, day, ShiftCodes.Off)] == 1, g);
                if (day > 1)
                {
                    Add(x[(staff.Id, day - 1, ShiftCodes.Night)] == 0, g);
                }
                else if (request.Carryover.TryGetValue(staff.Id, out var carry) &&
                         carry.Last4DaysShifts.LastOrDefault() == ShiftCodes.Night)
                {
                    // 전월 마지막 날 밤 근무 뒤 1일 희망 휴무는 지킬 수 없다.
                    Add(x[(staff.Id, day, ShiftCodes.Off)] == 0, g);
                }
            }
        }

        // 6. 월 휴무(OFF+W)는 휴무 기준(토요일과 일요일 수 + 1일) 이상이고 전 직원에게 고르게 나눈다.
        // 휴무 합계가 모자란 달은 완화 단계에 따라 일부 직원이 기준보다 한도 안에서 적게 쉰다(기준보다 많이 쉴 수는 없다).
        var plan = stage.Union ? RelaxationPlanner.UnionPlan(request) : RosterMath.PlanOffDays(request.Year, request.Month, staffList.Count, teams.Count, stage);
        var reducedFlags = new List<BoolVar>();
        foreach (var staff in staffList)
        {
            // 하한이 휴무 기준 이상이면 기준 이상을 고르게 나눈 범위이고, 기준보다 낮으면 완화로 줄일 수 있는 범위(합집합 모델이 섞인 하한을 가질 수 있다)다.
            string label = plan.Min >= plan.Basis
                ? $"'{staff.Name}'의 이번 달 휴무 {plan.Min}~{plan.Max}일(토·일 {RosterMath.WeekendDays(request.Year, request.Month)}일 + 1일 = {plan.Basis}일 이상, 전 직원 고르게)"
                : $"'{staff.Name}'의 이번 달 휴무 {plan.Min}~{plan.Max}일(토·일 {RosterMath.WeekendDays(request.Year, request.Month)}일 + 1일 = {plan.Basis}일, 완화로 최대 {plan.Basis - plan.Min}일까지 줄일 수 있는 한도 안)";
            var g = Group($"off_range_{staff.Id}", label);
            var offCount = LinearExpr.Sum(Enumerable.Range(1, days).Select(d => x[(staff.Id, d, ShiftCodes.Off)]));
            if (plan.Shortfall > 0 && stage.MaxReducedPeople is not null && !diagnosticMode)
            {
                // 줄어드는 사람 수를 세는 변수: 켜지지 않은 직원은 기준 이상, 켜진 직원은 기준 − 한도까지.
                var reduced = model.NewBoolVar($"off_reduced_{staff.Id}");
                reducedFlags.Add(reduced);
                Add(offCount >= plan.Basis - stage.OffDayDeviation * reduced, g);
            }
            else
            {
                Add(offCount >= plan.Min, g);
            }

            Add(offCount <= plan.Max, g);
        }

        if (reducedFlags.Count > 0)
        {
            model.Add(LinearExpr.Sum(reducedFlags) <= stage.MaxReducedPeople!.Value);
        }

        foreach (var staff in staffList)
        {
            request.Carryover.TryGetValue(staff.Id, out var carry);

            // 7. 연속 근무: 직원별 최대값까지(전월에서 이어진 날 포함). 길이 max+1인 모든 구간에 휴무가 하루 이상.
            // 연속 근무일을 늘린 단계는 한도가 4일인 직원의 한도만 늘린다(직원이 더 짧게 정한 한도는 사용자의 뜻이다).
            int maxRun = RelaxationOptions.ConsecutiveLimit(staff, stage.RelaxRun);
            bool relaxedRun = maxRun != staff.MaxConsecutiveDays;
            var gRun = Group($"max_run_{staff.Id}", relaxedRun
                ? $"'{staff.Name}'의 연속 근무 최대 {maxRun}일(연속 근무일 늘리기를 쓴 한도, 전월에서 이어진 날 포함)"
                : $"'{staff.Name}'의 연속 근무 최대 {maxRun}일(전월에서 이어진 날 포함)");
            for (int d = 1; d + maxRun <= horizon; d++)
            {
                Add(LinearExpr.Sum(Enumerable.Range(d, maxRun + 1).Select(day => Work(staff.Id, day))) <= maxRun, gRun);
            }

            if (relaxedRun)
            {
                int standard = RelaxationOptions.StandardConsecutiveDays;

                // 미리 보는 날은 다음 달이고 다음 달에는 늘린 한도가 없다. 월말에 이어진 연속 근무까지 합쳐 4일 한도를 미리 보는 날에 적용한다
                // (이번 달의 긴 연속 근무가 실제 일수로 다음 달 이월이 되어, 다음 달 첫날부터 휴무가 와야 하기 때문이다).
                for (int end = days + 1; end <= horizon; end++)
                {
                    Add(LinearExpr.Sum(Enumerable.Range(end - standard, standard + 1).Select(day => Work(staff.Id, day))) <= standard, gRun);
                }

                if (!diagnosticMode)
                {
                    AddRunCost(built, model, staff.Id, days, carry?.ConsecutiveWorkDaysAtMonthEnd ?? 0, Work);
                }
            }

            if (carry is { ConsecutiveWorkDaysAtMonthEnd: > 0 })
            {
                int cPrev = carry.ConsecutiveWorkDaysAtMonthEnd;
                int allowed = Math.Max(0, maxRun - cPrev);
                int window = Math.Min(horizon, Math.Max(1, maxRun + 1 - cPrev));
                Add(LinearExpr.Sum(Enumerable.Range(1, window).Select(day => Work(staff.Id, day))) <= allowed, gRun);
            }

            // 8. 밤 근무 3일 연속까지(전월에서 이어진 밤 포함)
            var gNight3 = Group($"night3_{staff.Id}", $"'{staff.Name}'의 밤 근무 3일 연속까지");
            for (int d = 1; d + 3 <= horizon; d++)
            {
                Add(LinearExpr.Sum(Enumerable.Range(d, 4).Select(day => x[(staff.Id, day, ShiftCodes.Night)])) <= 3, gNight3);
            }

            int nPrev = carry?.ConsecutiveNightsAtMonthEnd ?? 0;
            if (nPrev > 0)
            {
                int allowedNights = Math.Max(0, 3 - nPrev);
                int window = Math.Min(horizon, allowedNights + 1);
                Add(LinearExpr.Sum(Enumerable.Range(1, window).Select(day => x[(staff.Id, day, ShiftCodes.Night)])) <= allowedNights, gNight3);
            }

            // 9. 밤 근무가 끝나면 이틀 연속 휴무(전월 말 밤 근무 포함)
            var gRest = Group($"night_rest_{staff.Id}", $"'{staff.Name}'의 밤 근무 뒤 이틀 휴무");
            for (int d = 1; d < horizon; d++)
            {
                var endNight = model.NewBoolVar($"end_night_{staff.Id}_{d}");
                model.Add(endNight >= x[(staff.Id, d, ShiftCodes.Night)] - x[(staff.Id, d + 1, ShiftCodes.Night)]);
                Add(x[(staff.Id, d + 1, ShiftCodes.Off)] >= endNight, gRest);
                if (d + 2 <= horizon)
                {
                    Add(x[(staff.Id, d + 2, ShiftCodes.Off)] >= endNight, gRest);
                }
            }

            if (nPrev > 0)
            {
                // 전월이 밤 근무로 끝났다: 1일에 밤 근무를 이어 가지 않으면 1일·2일 휴무.
                var day1Night = x[(staff.Id, 1, ShiftCodes.Night)];
                Add(x[(staff.Id, 1, ShiftCodes.Off)] >= 1 - day1Night, gRest);
                if (horizon >= 2)
                {
                    Add(x[(staff.Id, 2, ShiftCodes.Off)] >= 1 - day1Night, gRest);
                }
            }
            else if (carry is { OffDaysAfterLastNightAtMonthEnd: 1 })
            {
                // 전월 말 밤 근무 뒤 하루만 쉬었다: 1일 휴무.
                Add(x[(staff.Id, 1, ShiftCodes.Off)] == 1, gRest);
            }

            // 9-1. 밤 근무 묶음 사이에는 낮·저녁·M 근무가 하루 이상 있어야 한다(휴무만으로는 두 묶음을 떼어 놓을 수 없다).
            // 밤 근무를 맡을 수 없는 직원(추가 밤 근무자가 아닌 일반·신규)은 일반 모드에서 밤 근무가 0으로 고정되어 이 규칙이 비어 있으므로 만들지 않는다.
            if (diagnosticMode || staff.Role == NurseRole.Leader || request.LeaderNightDelegates.Contains(staff.Id))
            {
                var gGap = Group($"night_gap_{staff.Id}", $"'{staff.Name}'의 밤 근무 묶음 사이 낮·저녁·M 근무 하루 이상");
                AddNightGapRule(model, x, staff.Id, carry, horizon, gGap);
            }

            // 10. 저녁 다음 날 낮 근무 금지(전월 마지막 날 포함)
            var gEd = Group($"e_to_d_{staff.Id}", $"'{staff.Name}'의 저녁 다음 날 낮 근무 금지");
            for (int d = 1; d < horizon; d++)
            {
                Add(x[(staff.Id, d, ShiftCodes.Evening)] + x[(staff.Id, d + 1, ShiftCodes.Day)] <= 1, gEd);
            }

            if (carry is { Last4DaysShifts.Count: > 0 } && carry.Last4DaysShifts[^1] == ShiftCodes.Evening)
            {
                Add(x[(staff.Id, 1, ShiftCodes.Day)] == 0, gEd);
            }
        }

        // 11. 서로 다른 팀의 신규는 같은 날 같은 근무 금지. 한 팀의 신규끼리는 팀 규칙(낮·저녁·밤은 팀마다 1명, M은 병동에서 1명)이
        // 이미 같은 근무를 막으므로, 신규 전체가 근무마다 하루 1명 이하라는 식이 팀 사이의 모든 짝을 막는다. 신규가 있는 팀이 둘 미만이면 짝이 없다.
        var newbies = staffList.Where(s => s.Role == NurseRole.Newbie).ToList();
        if (newbies.Select(s => s.TeamId).Distinct().Count() >= 2)
        {
            var g = Group("newbie_pairing", "서로 다른 팀의 신규가 같은 날 같은 근무를 하지 않기");
            for (int d = 1; d <= horizon; d++)
            {
                foreach (var shift in ShiftCodes.WorkingShifts)
                {
                    Add(LinearExpr.Sum(newbies.Select(s => x[(s.Id, d, shift)])) <= 1, g);
                }
            }
        }

        return built;
    }

    /// <summary>
    /// 한도를 늘린 직원의 4일을 넘는 연속 근무 비용 변수를 만든다. over[d]는 d일까지 5일 연속 근무(전월에서 이어진 날 포함)이면 켜지고
    /// (아래로만 묶으므로 최소화하면 정확히 센다), person은 그런 날이 하루라도 있으면 켜진다. 규칙이 아니라 비용이므로 풀이가 목적으로 쓸 때만 영향이 있다.
    /// </summary>
    private static void AddRunCost(RosterModel built, CpModel model, uint staffId, int days, int carriedDays, Func<uint, int, LinearExpr> work)
    {
        int window = RelaxationOptions.StandardConsecutiveDays + 1;
        var person = model.NewBoolVar($"run_person_{staffId}");
        built.RunPeople.Add(person);
        for (int d = 1; d <= days; d++)
        {
            var terms = new List<LinearExpr>();
            int carried = 0;
            for (int day = d - window + 1; day <= d; day++)
            {
                if (day >= 1)
                {
                    terms.Add(work(staffId, day));
                }
                else if (1 - day <= carriedDays)
                {
                    carried++;
                }
            }

            var over = model.NewBoolVar($"run_over_{staffId}_{d}");
            model.Add(over >= LinearExpr.Sum(terms) + carried - RelaxationOptions.StandardConsecutiveDays);
            model.Add(person >= over);
            built.RunExcess.Add(over);
        }
    }

    /// <summary>
    /// 밤 근무 묶음이 끝난 뒤 휴무(OFF, W)만 이어지다가 밤 근무가 다시 시작되는 것을 막는다(N 휴무… N 금지, 사이에 D·E·M이 있으면 허용).
    /// 보조 변수 gap[d]는 "d일이 휴무이고, d일까지 마지막으로 쉬지 않은 날이 밤 근무"라는 뜻이며 x로 완전히 정해진다.
    /// 첫날의 앞 상태는 전월 이월에서 온다: 월말에 밤 근무가 이어지거나(그 묶음은 이번 달로 이어진다) 월말 전에 끝난 뒤 휴무만 이어졌으면 앞선 밤 근무가 있는 것이다.
    /// 월말에 밤 근무가 이어지는 중이면 1일의 밤 근무는 같은 묶음이므로 막지 않고, 휴무만 이어진 뒤라면 1일의 밤 근무를 막는다.
    /// <paramref name="horizon"/>까지 날 단위 규칙으로 적용하므로 미리 보는 날에도 같은 코드로 걸린다.
    /// </summary>
    private static void AddNightGapRule(
        CpModel model,
        Dictionary<(uint, int, string), BoolVar> x,
        uint staffId,
        PreviousMonthCarryover? carry,
        int horizon,
        BoolVar? group)
    {
        bool continuesNight = carry is { ConsecutiveNightsAtMonthEnd: > 0 };
        bool offOnlyBefore = !continuesNight && carry is { OffOnlySinceLastNightAtMonthEnd: true };

        void Forbid(BoundedLinearExpression expression)
        {
            var constraint = model.Add(expression);
            if (group is not null)
            {
                constraint.OnlyEnforceIf(group);
            }
        }

        // 마지막 날의 gap은 뒤에 쓰는 날이 없어 만들지 않는다.
        var gap = new BoolVar?[horizon + 1];
        for (int d = 1; d < horizon; d++)
        {
            LinearExpr before = d == 1
                ? LinearExpr.Constant(continuesNight || offOnlyBefore ? 1 : 0)
                : x[(staffId, d - 1, ShiftCodes.Night)] + gap[d - 1]!;
            var off = x[(staffId, d, ShiftCodes.Off)];
            var g = model.NewBoolVar($"night_gap_{staffId}_{d}");
            gap[d] = g;
            model.Add(g <= off);
            model.Add(g <= before);
            model.Add(g >= off + before - 1);
        }

        if (offOnlyBefore)
        {
            Forbid(x[(staffId, 1, ShiftCodes.Night)] == 0);
        }

        for (int d = 2; d <= horizon; d++)
        {
            Forbid(x[(staffId, d, ShiftCodes.Night)] + gap[d - 1]! <= 1);
        }
    }

    /// <summary>
    /// 밤 근무(N)의 두 하드 제약을 넣는다. 둘 다 이번 달 날짜만 센다(미리 보는 날은 세지 않는다).
    /// - 모든 직원은 한 달에 N을 <see cref="RosterMath.MaxNightsPerMonth"/>회까지만 한다.
    /// - 같은 팀의 추가 밤 근무자끼리는 근속이 더 긴 사람이 더 짧은 사람보다 N을 많이 하지 않는다(근속이 같으면 순서 없음).
    ///   리더는 밤 근무가 4회로 고정이라 비교하지 않고, 근속 월수가 없는 사람은 사전 점검이 먼저 막으므로 여기서는 건너뛴다.
    /// 진단 모드에서는 팀마다 조건 묶음 하나씩 붙여 부딪히는 조건으로 알릴 수 있게 한다.
    /// </summary>
    private static void AddNightLimits(
        ScheduleRequest request,
        RosterModel built,
        IReadOnlyList<StaffMemberEntity> staffList,
        int days,
        Func<string, string, BoolVar?> group,
        Action<BoundedLinearExpression, BoolVar?> add)
    {
        var teams = request.MonthTeams;
        LinearExpr Nights(uint id) => LinearExpr.Sum(Enumerable.Range(1, days).Select(d => built.X[(id, d, ShiftCodes.Night)]));

        foreach (var team in teams)
        {
            string teamName = TeamRoster.Label(team, teams);
            var members = staffList.Where(s => s.TeamId == team.Id).ToList();

            var cap = group($"night_cap_{team.Id}", $"{teamName} 직원의 밤 근무 한 달 {RosterMath.MaxNightsPerMonth}회 이하");
            foreach (var s in members)
            {
                add(Nights(s.Id) <= RosterMath.MaxNightsPerMonth, cap);
            }

            var ranked = members
                .Where(s => s.Role != NurseRole.Leader && request.LeaderNightDelegates.Contains(s.Id) && s.TenureMonths is not null)
                .ToList();
            if (ranked.Select(s => s.TenureMonths).Distinct().Count() < 2)
            {
                continue;
            }

            var order = group($"tenure_order_{team.Id}", $"{teamName} 추가 밤 근무자의 근속 순서(근속이 긴 사람이 밤 근무를 더 많이 하지 않기: {string.Join(", ", ranked.OrderByDescending(s => s.TenureMonths).ThenBy(s => s.Id).Select(s => $"'{s.Name}' {s.TenureMonths}개월"))})");
            foreach (var longer in ranked)
            {
                foreach (var shorter in ranked.Where(s => s.TenureMonths < longer.TenureMonths))
                {
                    add(Nights(longer.Id) <= Nights(shorter.Id), order);
                }
            }
        }
    }
}

/// <summary>
/// 해를 찾을 때마다 위임을 호출하는 CP-SAT 콜백. 솔버 스레드에서 직렬로 호출된다.
/// </summary>
internal sealed class SolutionProgressCallback(Action<SolutionProgressCallback> onSolution) : CpSolverSolutionCallback
{
    public int SolutionCount { get; private set; }

    public override void OnSolutionCallback()
    {
        SolutionCount++;
        onSolution(this);
    }
}

/// <summary>
/// 엔진이 알린 중간 결과의 마지막 번호와 근무표를 잡아 둔다. 화면에 마지막으로 보인 근무표가 돌려주는 근무표와 같게 하는 데 쓴다.
/// 솔버 콜백과 엔진 스레드가 번갈아 부르며 동시에 부르지 않는다.
/// </summary>
internal sealed class ProgressLog(Action<ScheduleProgress>? onProgress)
{
    /// <summary>마지막으로 알린 번호. 아직 알리지 않았으면 0.</summary>
    public int Count { get; private set; }

    /// <summary>마지막으로 알린 근무표. 아직 알리지 않았으면 null.</summary>
    public Dictionary<uint, Dictionary<int, string>>? Shown { get; private set; }

    public void Report(ScheduleProgress progress)
    {
        Count = progress.SolutionCount;
        Shown = progress.Assignments;
        onProgress?.Invoke(progress);
    }

    /// <summary>근무표가 마지막으로 알린 근무표와 다르면(<see cref="CpSatSchedulerEngine.SameRoster"/>) 다음 번호로 알리고 true다.</summary>
    public bool ReportIfNotShown(Dictionary<uint, Dictionary<int, string>> roster, double elapsedSeconds, double objective, double bestBound)
    {
        if (CpSatSchedulerEngine.SameRoster(Shown, roster))
        {
            return false;
        }

        Report(new ScheduleProgress
        {
            SolutionCount = Count + 1,
            ElapsedSeconds = elapsedSeconds,
            Objective = objective,
            BestBound = bestBound,
            Assignments = roster
        });
        return true;
    }
}

/// <summary>
/// 마지막 다듬기가 지금까지 바꾼 근무표를 잡아 둔다. 처음에는 공정성 단계가 고른 근무표이고, 그 근무표의 공정성 목적값, 비교 그룹의 가장 큰 차이와
/// 4일을 넘는 연속 근무의 비용(<see cref="RosterModel.RunCostOf"/>)이 한도다.
/// 찾은 근무표가 <see cref="CpSatSchedulerEngine.ImprovesRefinement"/>를 지키고 4일을 넘는 연속 근무의 비용이 한도 이하이면 바꾸고 알린다. 공정성 목적값은 지금까지 바꾼 근무표의 값과 견주므로 알리는 값은 줄기만 한다.
/// 멈춘 뒤에 오는 근무표는 쓰지도 알리지도 않는다(풀이를 멈춰도 다른 작업이 찾은 근무표가 더 올 수 있다).
/// 솔버 콜백은 직렬로 호출되므로 잠그지 않는다.
/// </summary>
internal sealed class SingletonRefinement
{
    private readonly ScheduleRequest _request;
    private readonly RelaxationStage _stage;
    private readonly Action<Dictionary<uint, Dictionary<int, string>>, long>? _onImproved;
    private readonly CancellationToken _cancellationToken;

    public SingletonRefinement(
        ScheduleRequest request,
        RelaxationStage stage,
        Dictionary<uint, Dictionary<int, string>> chosen,
        Action<Dictionary<uint, Dictionary<int, string>>, long>? onImproved,
        CancellationToken cancellationToken)
    {
        _request = request;
        _stage = stage;
        _onImproved = onImproved;
        _cancellationToken = cancellationToken;
        Best = chosen;
        Singletons = CpSatSchedulerEngine.CountSingletonNights(request, chosen);
        FairnessLimit = CpSatSchedulerEngine.FairnessObjectiveValue(request, stage, chosen);
        Fairness = FairnessLimit;
        SpreadLimit = CpSatSchedulerEngine.MaxFairnessSpread(request, chosen);
        RunCostLimit = RosterModel.RunCostOf(request, chosen);
    }

    /// <summary>공정성 단계가 고른 근무표의 공정성 목적값. 다듬기 모델의 한도다.</summary>
    public long FairnessLimit { get; }

    /// <summary>공정성 단계가 고른 근무표의 비교 그룹 가장 큰 차이. 다듬기 모델의 한도다.</summary>
    public int SpreadLimit { get; }

    /// <summary>공정성 단계가 고른 근무표의 4일을 넘는 연속 근무 비용. 다듬기 모델의 한도다(연속 근무일을 늘리지 않은 단계는 0이다).</summary>
    public long RunCostLimit { get; }

    /// <summary>지금까지 바꾼 근무표(없으면 고른 근무표).</summary>
    public Dictionary<uint, Dictionary<int, string>> Best { get; private set; }

    /// <summary><see cref="Best"/>의 하루짜리 밤 묶음 수.</summary>
    public int Singletons { get; private set; }

    /// <summary><see cref="Best"/>의 공정성 목적값.</summary>
    public long Fairness { get; private set; }

    /// <summary>찾은 근무표를 견준다. 바꿨으면 알리고 true다.</summary>
    public bool Offer(Dictionary<uint, Dictionary<int, string>> candidate)
    {
        int singletons = CpSatSchedulerEngine.CountSingletonNights(_request, candidate);
        long fairness = CpSatSchedulerEngine.FairnessObjectiveValue(_request, _stage, candidate);
        int spread = CpSatSchedulerEngine.MaxFairnessSpread(_request, candidate);
        if (_cancellationToken.IsCancellationRequested ||
            !CpSatSchedulerEngine.ImprovesRefinement(singletons, Singletons, fairness, Fairness, spread, SpreadLimit) ||
            RosterModel.RunCostOf(_request, candidate) > RunCostLimit)
        {
            return false;
        }

        Best = candidate;
        Singletons = singletons;
        Fairness = fairness;
        _onImproved?.Invoke(candidate, fairness);
        return true;
    }
}

/// <summary>
/// 공정성 단계가 찾은 근무표를 화면에 알린다. 보통 단계가 고른 근무표를 찾으면 그것을 잡아 두고, 그 뒤에 오는 근무표는 알리지 않는다.
/// 화면에 마지막으로 보인 근무표가 돌려주는 근무표와 같아야 하기 때문이다.
/// </summary>
internal sealed class FairnessReports(ScheduleRequest request, Action<ScheduleProgress>? onProgress)
{
    /// <summary>보통 단계가 멈추게 한 고른 근무표. 아직 없으면 null.</summary>
    public Dictionary<uint, Dictionary<int, string>>? Balanced { get; private set; }

    /// <summary>근무표 하나를 알린다. 탐색을 멈춰야 하면 true. 고른 근무표를 이미 잡았으면 만들지도 알리지도 않고 멈추라고만 한다.</summary>
    public bool Report(Func<ScheduleProgress> next)
    {
        if (Balanced is not null)
        {
            return true;
        }

        var progress = next();
        onProgress?.Invoke(progress);
        if (!CpSatSchedulerEngine.StopsWhenBalanced(request.Options.FairnessEffort, progress.Assignments, request))
        {
            return false;
        }

        Balanced = progress.Assignments;
        return true;
    }
}
